using System.Globalization;
using MongoDB.Bson;
using MongoDB.Bson.Serialization;
using MongoDB.Bson.Serialization.Serializers;

namespace patentdesign.Utils;

public sealed class AppUserIdSerializer : SerializerBase<string>
{
    public override string Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args) =>
        context.Reader.GetCurrentBsonType() == BsonType.ObjectId
            ? context.Reader.ReadObjectId().ToString()
            : StringSerializer.Instance.Deserialize(context, args);

    // Registration uses GUID strings; accepting legacy ObjectIds must not change string writes.
    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, string value) =>
        StringSerializer.Instance.Serialize(context, args, value);
}

// Legacy migrated data stores some string fields as numbers; read either, always write strings.
public sealed class MixedStringSerializer : SerializerBase<string?>
{
    public override string? Deserialize(BsonDeserializationContext context, BsonDeserializationArgs args)
    {
        var reader = context.Reader;
        var bsonType = reader.GetCurrentBsonType();

        switch (bsonType)
        {
            case BsonType.String:
                return reader.ReadString();
            case BsonType.Int32:
                return reader.ReadInt32().ToString(CultureInfo.InvariantCulture);
            case BsonType.Int64:
                return reader.ReadInt64().ToString(CultureInfo.InvariantCulture);
            case BsonType.Double:
                return reader.ReadDouble().ToString(CultureInfo.InvariantCulture);
            case BsonType.Decimal128:
                return reader.ReadDecimal128().ToString();
            case BsonType.Null:
                reader.ReadNull();
                return null;
            default:
                throw new FormatException($"Cannot deserialize BSON type '{bsonType}' to string.");
        }
    }

    public override void Serialize(BsonSerializationContext context, BsonSerializationArgs args, string? value) =>
        StringSerializer.Instance.Serialize(context, args, value);
}
