using System.Reflection;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Driver;
using Moq;
using patentdesign.Controllers;
using patentdesign.Dtos.Response;
using patentdesign.Models;
using patentdesign.Services;

namespace patentdesign.Tests.Services;

public class AdminCreateFileTests
{
    private readonly Mock<IMongoCollection<Filling>> _files = new();
    private readonly AdminServices _service;
    private Filling? _existing;
    private Filling? _inserted;
    private BsonDocument? _filter;

    public AdminCreateFileTests()
    {
        var database = new Mock<IMongoDatabase>();
        database.Setup(d => d.GetCollection<Filling>("files", It.IsAny<MongoCollectionSettings>()))
            .Returns(_files.Object);
        _service = new AdminServices(database.Object, Options.Create(new PatentDesignDBSettings
        {
            FilesCollectionName = "files", CountersCollectionName = "counters",
            FinanceCollectionName = "finance", OppositionCollectionName = "oppositions",
            TicketCollectionName = "tickets", AttachmentCollectionName = "attachments"
        }), null!, NullLogger<AdminServices>.Instance, null!, null!);

        _files.Setup(c => c.FindAsync(It.IsAny<FilterDefinition<Filling>>(),
                It.IsAny<FindOptions<Filling, Filling>>(), It.IsAny<CancellationToken>()))
            .Returns((FilterDefinition<Filling> filter, FindOptions<Filling, Filling> _, CancellationToken _) =>
            {
                _filter = filter.Render(BsonSerializer.LookupSerializer<Filling>(), BsonSerializer.SerializerRegistry);
                var cursor = new Mock<IAsyncCursor<Filling>>();
                cursor.SetupGet(c => c.Current).Returns(_existing == null ? Array.Empty<Filling>() : new[] { _existing });
                cursor.SetupSequence(c => c.MoveNextAsync(It.IsAny<CancellationToken>())).ReturnsAsync(true).ReturnsAsync(false);
                return Task.FromResult(cursor.Object);
            });
        _files.Setup(c => c.InsertOneAsync(It.IsAny<Filling>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .Callback<Filling, InsertOneOptions, CancellationToken>((file, _, _) => _inserted = file)
            .Returns(Task.CompletedTask);
    }

    [Fact]
    public async Task Create_MapsEveryFillingMemberAndPersistsAppeals()
    {
        var dto = new CreateFileDto();
        foreach (var property in typeof(CreateFileDto).GetProperties())
        {
            var type = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            object value = type == typeof(string) ? property.Name
                : type == typeof(DateTime) ? new DateTime(2024, 2, 3, 4, 5, 6, DateTimeKind.Utc)
                : type == typeof(DateOnly) ? new DateOnly(2030, 1, 2)
                : type == typeof(bool) ? true
                : type == typeof(int) ? 42
                : type.IsEnum ? Enum.ToObject(type, 1)
                : Activator.CreateInstance(type)!;
            property.SetValue(dto, value);
        }
        dto.applicants = [new ApplicantInfo { Name = "Applicant" }];
        dto.Appeals = [new Appeal { Reason = "appeal reason" }];
        dto.ApplicationHistory = [new ApplicationInfo { NewValue = JsonDocument.Parse("{\"name\":\"New owner\"}").RootElement.Clone() }];

        var result = await _service.AdminCreateFile(dto);

        Assert.Same(result, _inserted);
        Assert.True(Guid.TryParse(result.Id, out _));
        Assert.Equal(dto.FileId, _filter!["FileId"].AsString);
        var modelMembers = typeof(Filling).GetProperties().Select(p => p.Name)
            .Concat(typeof(Filling).GetFields().Select(f => f.Name))
            .Where(name => name != nameof(Filling.Id)).OrderBy(name => name);
        Assert.Equal(modelMembers, typeof(CreateFileDto).GetProperties().Select(p => p.Name).OrderBy(name => name));
        foreach (var property in typeof(CreateFileDto).GetProperties())
        {
            var member = typeof(Filling).GetProperty(property.Name);
            var actual = member != null ? member.GetValue(result) : typeof(Filling).GetField(property.Name)!.GetValue(result);
            Assert.Equal(property.GetValue(dto), actual);
        }
        var bson = result.ToBsonDocument();
        Assert.Equal("appeal reason", bson["Appeals"][0]["Reason"].AsString);
        var restored = BsonSerializer.Deserialize<Filling>(bson);
        Assert.Equal("New owner", patentdesign.Utils.ApplicationHistoryShaper.TryGetPayloadString(
            restored.ApplicationHistory![0].NewValue, "name"));
    }

    [Fact]
    public async Task Create_RejectsMissingOrDuplicateFileIdWithoutInserting()
    {
        await Assert.ThrowsAsync<ArgumentException>(() => _service.AdminCreateFile(new CreateFileDto { FileId = " " }));
        _existing = new Filling { FileId = "existing" };
        await Assert.ThrowsAsync<ArgumentException>(() => _service.AdminCreateFile(new CreateFileDto { FileId = "existing" }));
        _files.Verify(c => c.InsertOneAsync(It.IsAny<Filling>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()), Times.Never);
    }

    [Fact]
    public async Task Create_DoesNotAcceptClientIdAndPropagatesWriteFailures()
    {
        var dto = JsonSerializer.Deserialize<CreateFileDto>("{\"fileId\":\"file-1\",\"id\":\"client-id\"}", new JsonSerializerOptions(JsonSerializerDefaults.Web))!;
        var created = await _service.AdminCreateFile(dto);
        Assert.NotEqual("client-id", created.Id);
        Assert.True(Guid.TryParse(created.Id, out _));
        Assert.Null(typeof(CreateFileDto).GetProperty("Id"));

        _files.Setup(c => c.InsertOneAsync(It.IsAny<Filling>(), It.IsAny<InsertOneOptions>(), It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("write failed"));
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => _service.AdminCreateFile(dto));
        Assert.Equal("write failed", exception.Message);
    }

    [Fact]
    public void CreateEndpoint_RequiresSuperAdminRole()
    {
        var method = typeof(AdminController).GetMethod(nameof(AdminController.CreateFile))!;
        Assert.Equal("SuperAdmin", method.GetCustomAttribute<AuthorizeAttribute>()!.Roles);
    }
}
