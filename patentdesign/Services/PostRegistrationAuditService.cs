using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using patentdesign.Dtos.Response;
using patentdesign.Models;

namespace patentdesign.Services;

public class PostRegistrationAuditService(
    IMongoDatabase database,
    IHttpContextAccessor httpContextAccessor,
    ILogger<PostRegistrationAuditService> logger,
    IOptions<PatentDesignDBSettings> settings)
{
    private readonly IMongoCollection<BsonDocument> _files =
        database.GetCollection<BsonDocument>(settings.Value.FilesCollectionName);

    public const string CollectionName = "postRegistrationActivity";
    public const string Approved = "Approved";
    public const string Rejected = "Rejected";
    public const string Queried = "Queried";
    public const string StatusChanged = "StatusChanged";

    public static readonly IReadOnlySet<FormApplicationTypes> PostRegistrationTypes = new HashSet<FormApplicationTypes>
    {
        FormApplicationTypes.Assignment, FormApplicationTypes.RegisteredUser, FormApplicationTypes.Merger,
        FormApplicationTypes.ChangeOfName, FormApplicationTypes.ChangeOfAddress, FormApplicationTypes.Amendment,
        FormApplicationTypes.License, FormApplicationTypes.Mortgage, FormApplicationTypes.CertifiedTrueCopy,
        FormApplicationTypes.Reclassification, FormApplicationTypes.ChangeOfAgent
    };

    private readonly IMongoCollection<AppUser> _users = database.GetCollection<AppUser>("appUsers");
    private readonly IMongoCollection<PostRegistrationActivity> _activity =
        database.GetCollection<PostRegistrationActivity>(CollectionName);

    private static int _indexesEnsured;

    public static bool IsPostRegistration(FormApplicationTypes type) => PostRegistrationTypes.Contains(type);

    public static string MapAction(ApplicationStatuses? newStatus) => newStatus switch
    {
        ApplicationStatuses.Approved or ApplicationStatuses.AutoApproved => Approved,
        ApplicationStatuses.Rejected or ApplicationStatuses.RejectedByExaminer => Rejected,
        ApplicationStatuses.AwaitingResponse or ApplicationStatuses.Re_conduct or ApplicationStatuses.FormalityFail => Queried,
        _ => StatusChanged
    };

    private static BsonArray EnumNames<T>() where T : struct, Enum
    {
        var values = Enum.GetValues<T>().Select(v => Convert.ToInt32(v)).ToList();
        var arr = new BsonArray(Enumerable.Repeat<BsonValue>(BsonNull.Value, values.Max() + 1));
        foreach (var v in Enum.GetValues<T>()) arr[Convert.ToInt32(v)] = v.ToString();
        return arr;
    }

    // Enums are stored as strings (legacy documents may hold ints); normalise both to int.
    private static BsonDocument ToInt(string path, BsonArray names) => new("$cond", new BsonArray
    {
        new BsonDocument("$eq", new BsonArray { new BsonDocument("$type", path), "string" }),
        new BsonDocument("$indexOfArray", new BsonArray { names, path }),
        new BsonDocument("$convert", new BsonDocument { { "input", path }, { "to", "int" }, { "onError", BsonNull.Value }, { "onNull", BsonNull.Value } })
    });

    private static BsonArray EnumMatchValues<T>(IEnumerable<T> values) where T : struct, Enum
    {
        var arr = new BsonArray();
        foreach (var v in values) { arr.Add(v.ToString()); arr.Add(Convert.ToInt32(v)); }
        return arr;
    }

    public static List<BsonDocument> BuildHistoryPipeline(PostRegistrationActivityQuery query,
        IReadOnlyCollection<string>? searchUserIds = null)
    {
        const string app = "ApplicationHistory";
        const string entry = "ApplicationHistory.StatusHistory";
        var types = query.ApplicationType.HasValue
            ? PostRegistrationTypes.Where(t => (int)t == query.ApplicationType.Value).ToList()
            : PostRegistrationTypes.ToList();
        var typeValues = EnumMatchValues(types);

        var fileMatch = new BsonDocument($"{app}.ApplicationType", new BsonDocument("$in", typeValues));
        if (query.FileType.HasValue)
            fileMatch.Add("Type", new BsonDocument("$in",
                EnumMatchValues(Enum.GetValues<FileTypes>().Where(t => (int)t == query.FileType.Value))));

        var staff = new BsonDocument("$or", new BsonArray
        {
            new BsonDocument($"{entry}.User", new BsonDocument("$nin", new BsonArray { BsonNull.Value, "", "System" })),
            new BsonDocument($"{entry}.UserId", new BsonDocument("$nin", new BsonArray { BsonNull.Value, "" }))
        });
        var entryMatch = new BsonDocument("$and", new BsonArray { staff });
        if (!string.IsNullOrWhiteSpace(query.TreatedById))
            entryMatch["$and"].AsBsonArray.Add(new BsonDocument($"{entry}.UserId", query.TreatedById));
        var dateRange = new BsonDocument();
        if (query.From.HasValue) dateRange.Add("$gte", PostRegistrationActivityQuery.ToUtc(query.From.Value));
        if (query.To.HasValue) dateRange.Add("$lte", PostRegistrationActivityQuery.ToUtc(query.To.Value));
        if (dateRange.ElementCount > 0)
            entryMatch["$and"].AsBsonArray.Add(new BsonDocument($"{entry}.Date", dateRange));

        var statusNames = EnumNames<ApplicationStatuses>();
        // Cheap pre-unwind filters (multikey indexes on ApplicationHistory.*).
        if (!string.IsNullOrWhiteSpace(query.TreatedById))
            fileMatch.Add($"{entry}.UserId", query.TreatedById);
        if (dateRange.ElementCount > 0)
            fileMatch.Add($"{entry}.Date", dateRange);
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var rx = new BsonRegularExpression(Regex.Escape(query.Search.Trim()), "i");
            var pre = new BsonArray
            {
                new BsonDocument("FileId", rx), new BsonDocument("TitleOfTradeMark", rx),
                new BsonDocument("TitleOfDesign", rx), new BsonDocument("TitleOfInvention", rx),
                new BsonDocument($"{entry}.User", rx)
            };
            if (searchUserIds is { Count: > 0 })
                pre.Add(new BsonDocument($"{entry}.UserId", new BsonDocument("$in", new BsonArray(searchUserIds))));
            fileMatch.Add("$or", pre);
        }
        var newStatus = ToInt($"${entry}.afterStatus", statusNames);
        var fileType = ToInt("$Type", EnumNames<FileTypes>());

        var stages = new List<BsonDocument>
        {
            new("$match", fileMatch),
            new("$unwind", new BsonDocument { { "path", "$" + app }, { "includeArrayIndex", "appIndex" } }),
            new("$match", new BsonDocument($"{app}.ApplicationType", new BsonDocument("$in", typeValues))),
            new("$unwind", new BsonDocument { { "path", "$" + entry }, { "includeArrayIndex", "entryIndex" } }),
            new("$match", entryMatch),
            new("$project", new BsonDocument
            {
                { "_id", new BsonDocument("$concat", new BsonArray
                    {
                        new BsonDocument("$toString", "$_id"), ":", new BsonDocument("$toString", "$appIndex"),
                        ":", new BsonDocument("$ifNull", new BsonArray { $"${app}.id", "" }),
                        ":", new BsonDocument("$toString", "$entryIndex")
                    }) },
                { "TreatedById", new BsonDocument("$ifNull", new BsonArray { $"${entry}.UserId", "" }) },
                { "TreatedByName", new BsonDocument("$ifNull", new BsonArray { $"${entry}.User", "" }) },
                { "TreatedByEmail", "" },
                { "FileId", new BsonDocument("$toString", "$_id") },
                { "FileNumber", new BsonDocument("$ifNull", new BsonArray { "$FileId", "" }) },
                { "FileTitle", new BsonDocument("$switch", new BsonDocument
                    {
                        { "branches", new BsonArray
                            {
                                new BsonDocument { { "case", new BsonDocument("$eq", new BsonArray { fileType, (int)FileTypes.TradeMark }) }, { "then", new BsonDocument("$ifNull", new BsonArray { "$TitleOfTradeMark", BsonNull.Value }) } },
                                new BsonDocument { { "case", new BsonDocument("$eq", new BsonArray { fileType, (int)FileTypes.Design }) }, { "then", new BsonDocument("$ifNull", new BsonArray { "$TitleOfDesign", BsonNull.Value }) } }
                            } },
                        { "default", new BsonDocument("$ifNull", new BsonArray { "$TitleOfInvention", BsonNull.Value }) }
                    }) },
                { "FileType", fileType },
                { "ApplicationId", new BsonDocument("$ifNull", new BsonArray { $"${app}.id", "" }) },
                { "ApplicationType", ToInt($"${app}.ApplicationType", EnumNames<FormApplicationTypes>()) },
                { "PreviousStatus", ToInt($"${entry}.beforeStatus", statusNames) },
                { "NewStatus", newStatus },
                { "Comment", new BsonDocument("$cond", new BsonArray
                    {
                        new BsonDocument("$in", new BsonArray { new BsonDocument("$ifNull", new BsonArray { $"${entry}.Message", "" }), new BsonArray { "" } }),
                        BsonNull.Value, $"${entry}.Message"
                    }) },
                { "OccurredAt", $"${entry}.Date" },
                { "Action", new BsonDocument("$switch", new BsonDocument
                    {
                        { "branches", new BsonArray
                            {
                                ActionBranch(newStatus, Approved, ApplicationStatuses.Approved, ApplicationStatuses.AutoApproved),
                                ActionBranch(newStatus, Rejected, ApplicationStatuses.Rejected, ApplicationStatuses.RejectedByExaminer),
                                ActionBranch(newStatus, Queried, ApplicationStatuses.AwaitingResponse, ApplicationStatuses.Re_conduct, ApplicationStatuses.FormalityFail)
                            } },
                        { "default", StatusChanged }
                    }) }
            })
        };

        var post = new BsonDocument();
        if (!string.IsNullOrWhiteSpace(query.Action)) post.Add("Action", query.Action);
        if (post.ElementCount > 0) stages.Add(new BsonDocument("$match", post));

        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var regex = new BsonRegularExpression(Regex.Escape(query.Search.Trim()), "i");
            var or = new BsonArray
            {
                new BsonDocument("TreatedByName", regex), new BsonDocument("FileNumber", regex), new BsonDocument("FileTitle", regex)
            };
            if (searchUserIds is { Count: > 0 })
                or.Add(new BsonDocument("TreatedById", new BsonDocument("$in", new BsonArray(searchUserIds))));
            stages.Add(new BsonDocument("$match", new BsonDocument("$or", or)));
        }
        return stages;
    }

    private static BsonDocument ActionBranch(BsonDocument status, string action, params ApplicationStatuses[] statuses) => new()
    {
        { "case", new BsonDocument("$in", new BsonArray { status, new BsonArray(statuses.Select(s => (int)s)) }) },
        { "then", action }
    };

    private async Task EnrichUsersAsync(List<PostRegistrationActivity> items, CancellationToken ct)
    {
        if (items.Count == 0) return;
        var ids = items.Select(i => i.TreatedById).Where(id => !string.IsNullOrEmpty(id)).Distinct().ToList();
        var names = items.Where(i => string.IsNullOrEmpty(i.TreatedById) && !string.IsNullOrWhiteSpace(i.TreatedByName))
            .Select(i => i.TreatedByName.Trim()).Distinct().ToList();
        var users = new List<AppUser>();
        if (ids.Count > 0)
            users.AddRange(await _users.Find(Builders<AppUser>.Filter.In(u => u.Id, ids)).ToListAsync(ct));
        foreach (var name in names)
        {
            var parts = name.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
            var f = Builders<AppUser>.Filter;
            var filter = f.Eq(u => u.Name, name);
            if (parts.Length == 2) filter |= f.Eq(u => u.FirstName, parts[0]) & f.Eq(u => u.LastName, parts[1]);
            var match = await _users.Find(filter).FirstOrDefaultAsync(ct);
            if (match == null) continue;
            users.Add(match);
            foreach (var item in items.Where(i => string.IsNullOrEmpty(i.TreatedById) && i.TreatedByName.Trim() == name))
                item.TreatedById = match.Id;
        }
        var byId = users.GroupBy(u => u.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var item in items)
        {
            if (!byId.TryGetValue(item.TreatedById, out var u)) continue;
            if (string.IsNullOrEmpty(item.TreatedByEmail)) item.TreatedByEmail = u.Email ?? "";
            if (string.IsNullOrWhiteSpace(item.TreatedByName))
                item.TreatedByName = !string.IsNullOrWhiteSpace(u.Name) ? u.Name! : $"{u.FirstName} {u.LastName}".Trim();
        }
        foreach (var item in items) item.OccurredAt = DateTime.SpecifyKind(item.OccurredAt, DateTimeKind.Utc);
    }

    /// <summary>
    /// Records a staff action on a post-registration application. Call only after the status write succeeded.
    /// The actor is always taken from the authenticated user's claims; calls without a staff actor are ignored.
    /// Never throws, so auditing cannot break the workflow.
    /// </summary>
    public async Task<PostRegistrationActivity?> RecordAsync(Filling? file, ApplicationInfo? application,
        ApplicationStatuses? previousStatus, ApplicationStatuses? newStatus, string? comment = null,
        string? action = null, CancellationToken cancellationToken = default)
    {
        try
        {
            if (file == null || application == null || !IsPostRegistration(application.ApplicationType))
                return null;
            var actorId = httpContextAccessor.HttpContext?.User.FindFirstValue(ClaimTypes.NameIdentifier);
            if (string.IsNullOrWhiteSpace(actorId))
                return null;

            var actor = await _users.Find(u => u.Id == actorId).FirstOrDefaultAsync(cancellationToken);
            var principal = httpContextAccessor.HttpContext!.User;
            var name = actor == null
                ? principal.FindFirstValue(ClaimTypes.Name) ?? ""
                : !string.IsNullOrWhiteSpace(actor.Name) ? actor.Name!
                : $"{actor.FirstName} {actor.LastName}".Trim();
            var email = actor?.Email ?? principal.FindFirstValue(ClaimTypes.Email) ?? "";

            var entry = new PostRegistrationActivity
            {
                TreatedById = actorId,
                TreatedByName = name,
                TreatedByEmail = email,
                FileId = file.Id,
                FileNumber = file.FileId,
                FileTitle = file.Type switch
                {
                    FileTypes.TradeMark => file.TitleOfTradeMark,
                    FileTypes.Design => file.TitleOfDesign,
                    _ => file.TitleOfInvention
                },
                FileType = (int)file.Type,
                ApplicationId = application.id,
                ApplicationType = (int)application.ApplicationType,
                Action = action ?? MapAction(newStatus),
                PreviousStatus = (int?)previousStatus,
                NewStatus = (int?)newStatus,
                Comment = string.IsNullOrWhiteSpace(comment) ? null : comment,
                OccurredAt = DateTime.UtcNow
            };
            EnsureIndexes();
            await _activity.InsertOneAsync(entry, cancellationToken: cancellationToken);
            return entry;
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to record post-registration activity for file {FileId}, application {ApplicationId}",
                file?.FileId, application?.id);
            return null;
        }
    }

    public async Task<RolePageDto<PostRegistrationActivity>> GetActivity(PostRegistrationActivityQuery query,
        CancellationToken cancellationToken = default)
    {
        query ??= new PostRegistrationActivityQuery();
        EnsureIndexes();
        List<string>? userIds = null;
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var rx = new BsonRegularExpression(Regex.Escape(query.Search.Trim()), "i");
            var uf = Builders<AppUser>.Filter;
            userIds = await _users.Find(uf.Or(uf.Regex(u => u.Email, rx), uf.Regex(u => u.Name, rx),
                    uf.Regex(u => u.FirstName, rx), uf.Regex(u => u.LastName, rx)))
                .Project(u => u.Id).Limit(500).ToListAsync(cancellationToken);
        }
        var stages = BuildHistoryPipeline(query, userIds);
        stages.Add(new BsonDocument("$facet", new BsonDocument
        {
            { "total", new BsonArray { new BsonDocument("$count", "n") } },
            { "items", new BsonArray
                {
                    new BsonDocument("$sort", new BsonDocument { { "OccurredAt", -1 }, { "_id", -1 } }),
                    new BsonDocument("$skip", query.Skip),
                    new BsonDocument("$limit", query.Take)
                }
            }
        }));
        var result = await _files.Aggregate(PipelineDefinition<BsonDocument, BsonDocument>.Create(stages),
            new AggregateOptions { AllowDiskUse = true }, cancellationToken).FirstOrDefaultAsync(cancellationToken);
        var totalArr = result != null && result.TryGetValue("total", out var t) ? t.AsBsonArray : null;
        long total = totalArr is { Count: > 0 } ? totalArr[0]["n"].ToInt64() : 0;
        var items = result != null && result.TryGetValue("items", out var it)
            ? it.AsBsonArray.Select(d => BsonSerializer.Deserialize<PostRegistrationActivity>(d.AsBsonDocument)).ToList()
            : new List<PostRegistrationActivity>();
        await EnrichUsersAsync(items, cancellationToken);
        return new RolePageDto<PostRegistrationActivity>
        {
            Items = items,
            TotalCount = total,
            Skip = query.Skip,
            Take = query.Take
        };
    }

    public static FilterDefinition<PostRegistrationActivity> BuildFilter(PostRegistrationActivityQuery query)
    {
        var builder = Builders<PostRegistrationActivity>.Filter;
        var filter = builder.Empty;
        if (!string.IsNullOrWhiteSpace(query.TreatedById))
            filter &= builder.Eq(a => a.TreatedById, query.TreatedById);
        if (query.ApplicationType.HasValue)
            filter &= builder.Eq(a => a.ApplicationType, query.ApplicationType.Value);
        if (query.FileType.HasValue)
            filter &= builder.Eq(a => a.FileType, query.FileType.Value);
        if (!string.IsNullOrWhiteSpace(query.Action))
            filter &= builder.Eq(a => a.Action, query.Action);
        if (query.From.HasValue)
            filter &= builder.Gte(a => a.OccurredAt, PostRegistrationActivityQuery.ToUtc(query.From.Value));
        if (query.To.HasValue)
            filter &= builder.Lte(a => a.OccurredAt, PostRegistrationActivityQuery.ToUtc(query.To.Value));
        if (!string.IsNullOrWhiteSpace(query.Search))
        {
            var regex = new MongoDB.Bson.BsonRegularExpression(Regex.Escape(query.Search.Trim()), "i");
            filter &= builder.Or(builder.Regex(a => a.TreatedByName, regex), builder.Regex(a => a.TreatedByEmail, regex),
                builder.Regex(a => a.FileNumber, regex), builder.Regex(a => a.FileTitle, regex));
        }
        return filter;
    }

    private void EnsureIndexes()
    {
        if (Interlocked.Exchange(ref _indexesEnsured, 1) == 1)
            return;
        try
        {
            var keys = Builders<PostRegistrationActivity>.IndexKeys;
            _activity.Indexes.CreateMany(new[]
            {
                new CreateIndexModel<PostRegistrationActivity>(keys.Descending(a => a.OccurredAt).Descending(a => a.Id),
                    new CreateIndexOptions { Name = "OccurredAt_-1__id_-1", Background = true }),
                new CreateIndexModel<PostRegistrationActivity>(keys.Ascending(a => a.TreatedById),
                    new CreateIndexOptions { Name = "TreatedById_1", Background = true }),
                new CreateIndexModel<PostRegistrationActivity>(keys.Ascending(a => a.ApplicationType),
                    new CreateIndexOptions { Name = "ApplicationType_1", Background = true }),
                new CreateIndexModel<PostRegistrationActivity>(keys.Ascending(a => a.FileType),
                    new CreateIndexOptions { Name = "FileType_1", Background = true }),
                new CreateIndexModel<PostRegistrationActivity>(keys.Ascending(a => a.Action),
                    new CreateIndexOptions { Name = "Action_1", Background = true }),
                new CreateIndexModel<PostRegistrationActivity>(keys.Ascending(a => a.FileNumber),
                    new CreateIndexOptions { Name = "FileNumber_1", Background = true })
            });
            var fk = Builders<BsonDocument>.IndexKeys;
            _files.Indexes.CreateMany(new[]
            {
                new CreateIndexModel<BsonDocument>(fk.Ascending("ApplicationHistory.ApplicationType"),
                    new CreateIndexOptions { Name = "ApplicationHistory.ApplicationType_1", Background = true }),
                new CreateIndexModel<BsonDocument>(fk.Descending("ApplicationHistory.StatusHistory.Date"),
                    new CreateIndexOptions { Name = "ApplicationHistory.StatusHistory.Date_-1", Background = true }),
                new CreateIndexModel<BsonDocument>(fk.Ascending("ApplicationHistory.StatusHistory.UserId"),
                    new CreateIndexOptions { Name = "ApplicationHistory.StatusHistory.UserId_1", Background = true })
            });
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _indexesEnsured, 0);
            logger.LogWarning(ex, "Failed to ensure postRegistrationActivity indexes");
        }
    }
}
