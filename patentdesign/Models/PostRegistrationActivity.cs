using MongoDB.Bson.Serialization.Attributes;

namespace patentdesign.Models;

public class PostRegistrationActivity
{
    [BsonId]
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string TreatedById { get; set; } = "";
    public string TreatedByName { get; set; } = "";
    public string TreatedByEmail { get; set; } = "";
    public string FileId { get; set; } = "";
    public string FileNumber { get; set; } = "";
    public string? FileTitle { get; set; }
    // Stored as ints so they serialize as integers in both Mongo and JSON.
    public int FileType { get; set; }
    public string ApplicationId { get; set; } = "";
    public int ApplicationType { get; set; }
    public string Action { get; set; } = "";
    public int? PreviousStatus { get; set; }
    public int? NewStatus { get; set; }
    public string? Comment { get; set; }
    [BsonDateTimeOptions(Kind = DateTimeKind.Utc)]
    public DateTime OccurredAt { get; set; }
}
