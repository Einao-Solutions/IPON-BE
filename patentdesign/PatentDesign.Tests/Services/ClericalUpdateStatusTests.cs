using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using patentdesign.Dtos.Request;
using patentdesign.Enums;
using patentdesign.Models;
using patentdesign.Services;
using Xunit;

namespace patentdesign.Tests.Services;

public class ClericalUpdateStatusTests
{
    [Theory]
    [InlineData(FileTypes.TradeMark, ApplicationStatuses.Re_conduct, ApplicationStatuses.AwaitingExaminer)]
    [InlineData(FileTypes.Patent, ApplicationStatuses.Re_conduct, ApplicationStatuses.AwaitingExaminer)]
    [InlineData(FileTypes.Design, ApplicationStatuses.Re_conduct, ApplicationStatuses.AwaitingExaminer)]
    [InlineData(FileTypes.TradeMark, ApplicationStatuses.AwaitingExaminer, ApplicationStatuses.AwaitingSearch)]
    [InlineData(FileTypes.Patent, ApplicationStatuses.AwaitingExaminer, ApplicationStatuses.AwaitingExaminer)]
    [InlineData(FileTypes.Design, ApplicationStatuses.AwaitingExaminer, ApplicationStatuses.AwaitingExaminer)]
    [InlineData(FileTypes.TradeMark, ApplicationStatuses.Approved, ApplicationStatuses.Approved)]
    [InlineData(FileTypes.Patent, ApplicationStatuses.Approved, ApplicationStatuses.Approved)]
    [InlineData(FileTypes.Design, ApplicationStatuses.Approved, ApplicationStatuses.Approved)]
    public async Task SuccessfulUpdate_RoutesFileAndOriginalApplication(
        FileTypes type, ApplicationStatuses initialStatus, ApplicationStatuses expectedStatus)
    {
        var store = new ClericalStore(type, initialStatus);

        var result = await store.Service.ApplyClericalUpdateToFile("file-1", "clerical-1");

        Assert.True(result);
        Assert.NotNull(store.Update);
        var changes = store.Update!["$set"].AsBsonDocument;
        if (changes.TryGetValue(nameof(Filling.FileStatus), out var status))
            Assert.Equal((int)expectedStatus, status.AsInt32);
        else
            Assert.Equal(initialStatus, expectedStatus);
        var applications = changes[nameof(Filling.ApplicationHistory)].AsBsonArray;
        Assert.Equal((int)expectedStatus, applications[0][nameof(ApplicationInfo.CurrentStatus)].AsInt32);
        Assert.Equal((int)ApplicationStatuses.AutoApproved, applications[1][nameof(ApplicationInfo.CurrentStatus)].AsInt32);
        Assert.True(changes[nameof(Filling.ClericalUpdates)][0][nameof(ClericalUpdate.IsApproved)].AsBoolean);
    }

    [Theory]
    [InlineData(FileTypes.TradeMark)]
    [InlineData(FileTypes.Patent)]
    [InlineData(FileTypes.Design)]
    public async Task UnpaidUpdate_DoesNotPersistStatusChanges(FileTypes type)
    {
        var store = new ClericalStore(type, ApplicationStatuses.Re_conduct, paid: false);

        var result = await store.Service.ApplyClericalUpdateToFile("file-1", "clerical-1");

        Assert.False(result);
        Assert.Null(store.Update);
        Assert.Equal(ApplicationStatuses.Re_conduct, store.File.ApplicationHistory[0].CurrentStatus);
        Assert.False(store.File.ClericalUpdates[0].IsApproved);
    }

    [Theory]
    [InlineData(FileTypes.TradeMark)]
    [InlineData(FileTypes.Patent)]
    [InlineData(FileTypes.Design)]
    public async Task Amendment_RequiringApproval_DoesNotMoveReconductFile(FileTypes type)
    {
        var store = new ClericalStore(type, ApplicationStatuses.Re_conduct);
        store.File.ApplicationHistory[1].ApplicationType = FormApplicationTypes.Amendment;

        var result = await store.Service.ApplyClericalUpdateToFile("file-1", "clerical-1");

        Assert.True(result);
        var changes = store.Update!["$set"].AsBsonDocument;
        Assert.False(changes.Contains(nameof(Filling.FileStatus)));
        var applications = changes[nameof(Filling.ApplicationHistory)].AsBsonArray;
        Assert.Equal((int)ApplicationStatuses.Re_conduct, applications[0][nameof(ApplicationInfo.CurrentStatus)].AsInt32);
        Assert.Equal((int)ApplicationStatuses.AwaitingApproval, applications[1][nameof(ApplicationInfo.CurrentStatus)].AsInt32);
    }

    private sealed class ClericalStore
    {
        public FilesServices Service { get; }
        public Filling File { get; }
        public BsonDocument? Update { get; private set; }

        public ClericalStore(FileTypes type, ApplicationStatuses initialStatus, bool paid = true)
        {
            File = new Filling
            {
                FileId = "file-1",
                Type = type,
                FileStatus = initialStatus,
                applicants = [new ApplicantInfo { Name = "Original name" }],
                ApplicationHistory =
                [
                    new ApplicationInfo { id = "original-1", CurrentStatus = initialStatus },
                    new ApplicationInfo
                    {
                        id = "clerical-1",
                        ApplicationType = FormApplicationTypes.ClericalUpdate,
                        CurrentStatus = ApplicationStatuses.AwaitingPayment,
                        PaymentId = "123456789012"
                    }
                ],
                ClericalUpdates =
                [
                    new ClericalUpdate
                    {
                        Id = "clerical-1",
                        UpdateType = "ApplicantName",
                        NewApplicantName = "Corrected name"
                    }
                ]
            };
            var files = new Mock<IMongoCollection<Filling>>();
            files.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<Filling>>(),
                    It.IsAny<FindOptions<Filling, Filling>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Cursor(new[] { File }));
            files.Setup(c => c.UpdateOneAsync(It.IsAny<FilterDefinition<Filling>>(),
                    It.IsAny<UpdateDefinition<Filling>>(), It.IsAny<UpdateOptions>(), It.IsAny<CancellationToken>()))
                .Callback<FilterDefinition<Filling>, UpdateDefinition<Filling>, UpdateOptions, CancellationToken>((_, update, _, _) =>
                    Update = update.Render(BsonSerializer.LookupSerializer<Filling>(), BsonSerializer.SerializerRegistry).AsBsonDocument)
                .ReturnsAsync(new UpdateResult.Acknowledged(1, 1, null));
            var users = new Mock<IMongoCollection<AppUser>>();
            users.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<AppUser>>(),
                    It.IsAny<FindOptions<AppUser, AppUser>>(), It.IsAny<CancellationToken>()))
                .ReturnsAsync(() => Cursor(Array.Empty<AppUser>()));
            var database = new Mock<IMongoDatabase>();
            database.Setup(d => d.GetCollection<Filling>("files", It.IsAny<MongoCollectionSettings>()))
                .Returns(files.Object);
            database.Setup(d => d.GetCollection<AppUser>("appUsers", It.IsAny<MongoCollectionSettings>()))
                .Returns(users.Object);
            var settings = Options.Create(new PatentDesignDBSettings { FilesCollectionName = "files" });
            var remita = new FakeRemita();
            remita.Statuses["123456789012"] = paid ? "00" : "021";
            var payments = new PaymentService(database.Object, settings, remita, NullLogger<PaymentService>.Instance);
            Service = new FilesServices(database.Object, settings, remita, NullLogger<FilesServices>.Instance,
                payments, null!, null!);
        }

        private static IAsyncCursor<T> Cursor<T>(IEnumerable<T> items)
        {
            var cursor = new Mock<IAsyncCursor<T>>();
            cursor.SetupGet(c => c.Current).Returns(items);
            cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>()))
                .ReturnsAsync(true).ReturnsAsync(false);
            return cursor.Object;
        }
    }
}

[Trait("Category", "Integration")]
public class ClericalUpdateCreationMongoTests : IDisposable
{
    private readonly MongoClient _client = new("mongodb://localhost:27017/?serverSelectionTimeoutMS=3000");
    private readonly string _databaseName = "pd_clerical_creation_it_" + Guid.NewGuid().ToString("N");
    private readonly IMongoDatabase _database;
    private readonly FilesServices _service;

    public ClericalUpdateCreationMongoTests()
    {
        _database = _client.GetDatabase(_databaseName);
        var settings = Options.Create(new PatentDesignDBSettings
        {
            FilesCollectionName = "files", CountersCollectionName = "counters",
            FinanceCollectionName = "finance", OppositionCollectionName = "oppositions",
            TicketCollectionName = "tickets", AttachmentCollectionName = "attachments"
        });
        var remita = new FakeRemita();
        var payments = new PaymentService(_database, settings, remita, NullLogger<PaymentService>.Instance);
        _service = new FilesServices(_database, settings, remita, NullLogger<FilesServices>.Instance,
            payments, null!, null!);
    }

    public static IEnumerable<object[]> ArrayStates()
    {
        foreach (var type in new[] { FileTypes.TradeMark, FileTypes.Patent, FileTypes.Design })
        for (var history = 0; history < 4; history++)
        for (var clerical = 0; clerical < 4; clerical++)
            yield return new object[] { type, history, clerical };
    }

    [Theory]
    [MemberData(nameof(ArrayStates))]
    public async Task Creation_HandlesMissingNullEmptyAndPopulatedArrays(
        FileTypes type, int historyState, int clericalState)
    {
        await Seed(type, historyState, clericalState);
        var before = await Document();

        var id = await _service.ClericalUpdate(Request());

        Assert.True(Guid.TryParse(id, out _));
        var after = await Document();
        var history = after[nameof(Filling.ApplicationHistory)].AsBsonArray;
        var clerical = after[nameof(Filling.ClericalUpdates)].AsBsonArray;
        Assert.Equal(historyState == 3 ? 2 : 1, history.Count);
        Assert.Equal(clericalState == 3 ? 2 : 1, clerical.Count);
        if (historyState == 3)
            Assert.Equal(before[nameof(Filling.ApplicationHistory)][0], history[0]);
        if (clericalState == 3)
            Assert.Equal(before[nameof(Filling.ClericalUpdates)][0], clerical[0]);
        var application = BsonSerializer.Deserialize<ApplicationInfo>(history.Last().AsBsonDocument);
        var record = BsonSerializer.Deserialize<ClericalUpdate>(clerical.Last().AsBsonDocument);
        Assert.Equal(id, application.id);
        Assert.Equal(id, record.Id);
        Assert.Equal(FormApplicationTypes.ClericalUpdate, application.ApplicationType);
        Assert.Equal(ApplicationStatuses.AwaitingPayment, application.CurrentStatus);
        Assert.Equal("$FileId", Assert.Single(application.StatusHistory).User);
        Assert.Equal("$ApplicationHistory", Assert.Single(record.NewApplicantNames!));
        Assert.False(record.IsAmendment);
        Assert.Equal(before[nameof(Filling.FileStatus)], after[nameof(Filling.FileStatus)]);
        Assert.Equal(before[nameof(Filling.applicants)], after[nameof(Filling.applicants)]);
    }

    [Theory]
    [InlineData(ApplicationStatuses.Publication)]
    [InlineData(ApplicationStatuses.AwaitingCertification)]
    public async Task Creation_PreservesAmendmentClassificationAndPaidIdempotency(ApplicationStatuses status)
    {
        await Seed(FileTypes.TradeMark, 1, 1, status);
        var request = Request();
        request.PaymentRRR = "123456789012";

        var id = await _service.ClericalUpdate(request);
        Assert.True(Guid.TryParse(id, out _));
        Assert.Equal(id, await _service.ClericalUpdate(request));

        var after = await Document();
        var application = BsonSerializer.Deserialize<ApplicationInfo>(Assert.Single(after[nameof(Filling.ApplicationHistory)].AsBsonArray).AsBsonDocument);
        var record = BsonSerializer.Deserialize<ClericalUpdate>(Assert.Single(after[nameof(Filling.ClericalUpdates)].AsBsonArray).AsBsonDocument);
        Assert.Equal(FormApplicationTypes.Amendment, application.ApplicationType);
        Assert.Equal(id, application.id);
        Assert.Equal(id, record.Id);
        Assert.True(record.IsAmendment);
        Assert.Equal(status, (await _database.GetCollection<Filling>("files").Find(f => f.FileId == "file-1").SingleAsync()).FileStatus);
    }

    [Fact]
    public async Task ConcurrentFreeUpdates_PreserveBothRecordsAndHistories()
    {
        await Seed(FileTypes.TradeMark, 1, 1);

        var ids = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => _service.ClericalUpdate(Request())));

        Assert.All(ids, id => Assert.True(Guid.TryParse(id, out _)));
        Assert.Equal(8, ids.Distinct().Count());
        var file = await _database.GetCollection<Filling>("files").Find(f => f.FileId == "file-1").SingleAsync();
        Assert.Equal(ids.OrderBy(id => id), file.ApplicationHistory!.Select(a => a.id).OrderBy(id => id));
        Assert.Equal(ids.OrderBy(id => id), file.ClericalUpdates!.Select(c => c.Id).OrderBy(id => id));
    }

    private static ClericalUpdateDto Request() => new()
    {
        FileId = "file-1", UserId = "user-1", PaymentRRR = "Free",
        UpdateType = ClericalUpdateTypes.ApplicantName, ApplicantName = "$ApplicationHistory"
    };

    private async Task Seed(FileTypes type, int historyState, int clericalState,
        ApplicationStatuses status = ApplicationStatuses.Approved)
    {
        await _database.GetCollection<AppUser>("appUsers").InsertOneAsync(new AppUser { Id = "user-1", Name = "$FileId" });
        var document = new Filling
        {
            Id = "file-document-1", FileId = "file-1", Type = type, FileStatus = status,
            applicants = [new ApplicantInfo { Name = "Original name" }],
            ApplicationHistory = [new ApplicationInfo { id = "original-1" }],
            ClericalUpdates = [new ClericalUpdate { Id = "previous-1", PaymentRRR = "previous" }]
        }.ToBsonDocument();
        SetArrayState(document, nameof(Filling.ApplicationHistory), historyState);
        SetArrayState(document, nameof(Filling.ClericalUpdates), clericalState);
        await _database.GetCollection<BsonDocument>("files").InsertOneAsync(document);
    }

    private static void SetArrayState(BsonDocument document, string field, int state)
    {
        switch (state)
        {
            case 0: document.Remove(field); break;
            case 1: document[field] = BsonNull.Value; break;
            case 2: document[field] = new BsonArray(); break;
        }
    }

    private Task<BsonDocument> Document() => _database.GetCollection<BsonDocument>("files")
        .Find(new BsonDocument("_id", "file-document-1")).SingleAsync();

    public void Dispose() => _client.DropDatabase(_databaseName);
}
