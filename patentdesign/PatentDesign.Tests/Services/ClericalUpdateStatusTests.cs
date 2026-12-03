using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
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
