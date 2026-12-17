using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Driver;
using patentdesign.Dtos.Response;
using patentdesign.Models;
using patentdesign.Services;

namespace patentdesign.Tests.Services;

[Trait("Category", "Integration")]
public class PostRegistrationActivityMongoTests : IDisposable
{
    private readonly MongoClient _client = new("mongodb://localhost:27017/?serverSelectionTimeoutMS=3000");
    private readonly string _databaseName = "pd_postreg_it_" + Guid.NewGuid().ToString("N");
    private readonly IMongoDatabase _database;
    private readonly PostRegistrationAuditService _service;
    private static readonly DateTime T0 = new(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public PostRegistrationActivityMongoTests()
    {
        _database = _client.GetDatabase(_databaseName);
        _service = new PostRegistrationAuditService(_database, new HttpContextAccessor(),
            NullLogger<PostRegistrationAuditService>.Instance,
            Options.Create(new PatentDesignDBSettings { FilesCollectionName = "files" }));
    }

    private static BsonDocument Entry(int minutes, string? user, string? userId, string after, string before = "AwaitingExaminer") => new()
    {
        { "Date", T0.AddMinutes(minutes) }, { "Message", "msg" }, { "beforeStatus", before }, { "afterStatus", after },
        { "User", (BsonValue?)user ?? BsonNull.Value }, { "UserId", (BsonValue?)userId ?? BsonNull.Value }
    };

    private async Task Seed()
    {
        await _database.GetCollection<BsonDocument>("appUsers").InsertOneAsync(new BsonDocument
        {
            { "_id", "staff1" }, { "FirstName", "Ada" }, { "LastName", "Obi" }, { "Email", "ada@ipo.ng" }
        });
        await _database.GetCollection<BsonDocument>("files").InsertManyAsync(new[]
        {
            new BsonDocument
            {
                { "_id", "f1" }, { "FileId", "TM/2024/1" }, { "Type", "TradeMark" }, { "TitleOfTradeMark", "ACME" },
                { "ApplicationHistory", new BsonArray
                    {
                        new BsonDocument { { "id", "new" }, { "ApplicationType", "NewApplication" },
                            { "StatusHistory", new BsonArray { Entry(1, "Ada Obi", "staff1", "Approved") } } },
                        new BsonDocument { { "id", "asg" }, { "ApplicationType", "Assignment" },
                            { "StatusHistory", new BsonArray
                                {
                                    Entry(2, null, null, "AwaitingSearch", "AwaitingPayment"),
                                    Entry(3, "Ada Obi", "staff1", "Approved"),
                                    Entry(4, "Ada Obi", "staff1", "AwaitingResponse")
                                } } }
                    } }
            },
            new BsonDocument
            {
                { "_id", "f2" }, { "FileId", "PT/2024/2" }, { "Type", "Patent" }, { "TitleOfInvention", "Widget" },
                { "ApplicationHistory", new BsonArray
                    {
                        new BsonDocument { { "id", "ren" }, { "ApplicationType", "LicenseRenewal" },
                            { "StatusHistory", new BsonArray { Entry(5, "Ada Obi", "staff1", "Approved") } } },
                        new BsonDocument { { "id", "lic" }, { "ApplicationType", "License" },
                            { "StatusHistory", new BsonArray { Entry(6, "Ada Obi", null, "Rejected"), Entry(7, "Ada Obi", "staff1", "KivExaminer") } } }
                    } }
            }
        });
    }

    private Task<RolePageDto<PostRegistrationActivity>> Get(PostRegistrationActivityQuery q) => _service.GetActivity(q);

    [Fact]
    public async Task ReturnsHistoricalPostRegistrationStaffEntriesNewestFirst()
    {
        await Seed();
        var page = await Get(new PostRegistrationActivityQuery { Take = 100 });
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(new[] { 7, 6, 4, 3 }, page.Items.Select(i => (int)(i.OccurredAt - T0).TotalMinutes));
        Assert.DoesNotContain(page.Items, i => i.ApplicationId is "new" or "ren");
        Assert.All(page.Items, i => Assert.Equal(DateTimeKind.Utc, i.OccurredAt.Kind));

        var queried = page.Items.Single(i => i.Id == "f1:1:asg:2");
        Assert.Equal("Queried", queried.Action);
        Assert.Equal("ada@ipo.ng", queried.TreatedByEmail);
        Assert.Equal("TM/2024/1", queried.FileNumber);
        Assert.Equal("ACME", queried.FileTitle);
        Assert.Equal(2, queried.FileType);
        Assert.Equal(5, queried.ApplicationType);
        Assert.Equal(16, queried.NewStatus);
        Assert.Equal(4, queried.PreviousStatus);

        var byName = page.Items.Single(i => i.Id == "f2:1:lic:0");
        Assert.Equal("Rejected", byName.Action);
        Assert.Equal("staff1", byName.TreatedById);
        Assert.Equal("StatusChanged", page.Items.Single(i => i.Id == "f2:1:lic:1").Action);
    }

    [Fact]
    public async Task PagingKeepsOrderAndTotal()
    {
        await Seed();
        var p1 = await Get(new PostRegistrationActivityQuery { Skip = 0, Take = 3 });
        var p2 = await Get(new PostRegistrationActivityQuery { Skip = 3, Take = 3 });
        Assert.Equal(4, p1.TotalCount);
        Assert.Equal(4, p2.TotalCount);
        Assert.Equal(new[] { "f2:1:lic:1", "f2:1:lic:0", "f1:1:asg:2", "f1:1:asg:1" }, p1.Items.Concat(p2.Items).Select(i => i.Id));
    }

    [Fact]
    public async Task NoParametersReturnsAllNewestFirst()
    {
        await Seed();
        var page = await Get(new PostRegistrationActivityQuery());
        Assert.Equal(4, page.TotalCount);
        Assert.Equal(0, page.Skip);
        Assert.Equal(10, page.Take);
        Assert.Equal(page.Items.OrderByDescending(i => i.OccurredAt).Select(i => i.Id), page.Items.Select(i => i.Id));
    }

    [Fact]
    public async Task EmptyCollectionReturnsEmptyItems()
    {
        var page = await Get(new PostRegistrationActivityQuery { Skip = 0, Take = 10 });
        Assert.NotNull(page.Items);
        Assert.Empty(page.Items);
        Assert.Equal(0, page.TotalCount);
    }

    [Fact]
    public async Task EmptyApplicationIdsStillProduceUniqueRowIds()
    {
        await _database.GetCollection<BsonDocument>("files").InsertOneAsync(new BsonDocument
        {
            { "_id", "f3" }, { "FileId", "F/TM/O/2024/249656" }, { "Type", "TradeMark" }, { "TitleOfTradeMark", "ZETA" },
            { "ApplicationHistory", new BsonArray
                {
                    new BsonDocument { { "id", "" }, { "ApplicationType", "Merger" }, { "StatusHistory", new BsonArray { Entry(1, "Ada Obi", "staff1", "Approved") } } },
                    new BsonDocument { { "ApplicationType", "ChangeOfName" }, { "StatusHistory", new BsonArray { Entry(1, "Ada Obi", "staff1", "Approved") } } }
                } }
        });
        var page = await Get(new PostRegistrationActivityQuery());
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(2, page.Items.Select(i => i.Id).Distinct().Count());
    }

    [Theory]
    [InlineData("F/TM/O/2024/249656", 1)]
    [InlineData("f/tm/o/2024", 1)]
    [InlineData("TM/2024/1", 2)]
    [InlineData("widget", 2)]
    [InlineData("Ada Obi", 5)]
    [InlineData("ADA@IPO.NG", 3)]
    [InlineData("nomatch", 0)]
    public async Task SearchMatchesFileNumberTitleNameAndEmail(string search, int expected)
    {
        await Seed();
        await _database.GetCollection<BsonDocument>("files").InsertOneAsync(new BsonDocument
        {
            { "_id", "f3" }, { "FileId", "F/TM/O/2024/249656" }, { "Type", "TradeMark" }, { "TitleOfTradeMark", "ZETA" },
            { "ApplicationHistory", new BsonArray
                {
                    new BsonDocument { { "ApplicationType", "Merger" }, { "StatusHistory", new BsonArray { Entry(8, "Ada Obi", null, "Approved") } } }
                } }
        });
        var page = await Get(new PostRegistrationActivityQuery { Search = search, Take = 100 });
        Assert.Equal(expected, page.TotalCount);
        Assert.Equal(expected, page.Items.Count);
    }

    [Fact]
    public async Task FiltersAndSearchApply()
    {
        await Seed();
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { FileType = 0 })).TotalCount);
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { FileType = 2 })).TotalCount);
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { ApplicationType = 19 })).TotalCount);
        Assert.Equal(0, (await Get(new PostRegistrationActivityQuery { ApplicationType = 0 })).TotalCount);
        Assert.Equal(1, (await Get(new PostRegistrationActivityQuery { Action = "Approved" })).TotalCount);
        Assert.Equal(3, (await Get(new PostRegistrationActivityQuery { TreatedById = "staff1" })).TotalCount);
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { From = T0.AddMinutes(4), To = T0.AddMinutes(6) })).TotalCount);
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { Search = "acme" })).TotalCount);
        Assert.Equal(3, (await Get(new PostRegistrationActivityQuery { Search = "ada@ipo" })).TotalCount);
        Assert.Equal(2, (await Get(new PostRegistrationActivityQuery { Search = "PT/2024" })).TotalCount);
    }

    public void Dispose() => _client.DropDatabase(_databaseName);
}
