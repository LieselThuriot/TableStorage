using System.ComponentModel;

namespace TableStorage;

public interface IPolymorphicBlobMapper<TBase>
    where TBase : class, IBlobEntity
{
    public string DiscriminatorTagKey { get; }
    public TableDiscriminatorMode? DiscriminatorMode { get; }
    public bool TryGetDiscriminatorValue(Type derivedType, out string? value);
    public IReadOnlyCollection<string> GetDiscriminatorValuesForType(Type targetType);
    public BinaryData Serialize(IBlobSerializer serializer, string containerName, TBase entity, out string discriminatorValue);
    public ValueTask<TBase?> DeserializeAsync(IBlobSerializer serializer, string containerName, string? discriminatorValue, Stream content, CancellationToken cancellationToken);
    public TBase? DeserializeSync(IBlobSerializer serializer, string containerName, string? discriminatorValue, BinaryData content);
    public Dictionary<string, string> GetTags(TBase entity);
}

[EditorBrowsable(EditorBrowsableState.Never)]
public static class PolymorphicBlobHelpers
{
    public static T? DeserializeSync<T>(IBlobSerializer serializer, string containerName, BinaryData content)
        where T : IBlobEntity
    {
        if (serializer is ISyncBlobSerializer syncSerializer)
        {
            return syncSerializer.Deserialize<T>(containerName, content);
        }

        Stream stream = content.ToStream();
        try
        {
            ValueTask<T?> task = serializer.DeserializeAsync<T>(containerName, stream, CancellationToken.None);
#pragma warning disable VSTHRD002 // Fallback for custom IBlobSerializer implementations that only expose async deserialization.
            return task.IsCompleted ? task.Result : task.AsTask().GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        }
        finally
        {
            stream.Dispose();
        }
    }

    internal static (string PartitionKey, string RowKey) ResolveEntityKeys<TBase>(
        IPolymorphicBlobMapper<TBase> mapper,
        TBase entity)
        where TBase : class, IBlobEntity
    {
        string partitionKey = entity.PartitionKey;
        string rowKey = entity.RowKey;

        if (mapper.DiscriminatorMode is TableDiscriminatorMode.PartitionKey or TableDiscriminatorMode.RowKey
            && mapper.TryGetDiscriminatorValue(entity.GetType(), out string? discriminatorValue)
            && discriminatorValue is not null)
        {
            if (mapper.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
            {
                partitionKey = discriminatorValue;
            }
            else
            {
                rowKey = discriminatorValue;
            }
        }

        return (partitionKey, rowKey);
    }

    internal static string? ExtractDiscriminator<TBase>(
        IPolymorphicBlobMapper<TBase> mapper,
        string blobName,
        IDictionary<string, string>? metadata)
        where TBase : class, IBlobEntity
    {
        if (mapper.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            return BlobId.Parse(blobName).PartitionKey;
        }

        if (mapper.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            return BlobId.Parse(blobName).RowKey;
        }

        return TryGetMetadataValue(metadata, mapper.DiscriminatorTagKey, out string? value)
            ? value
            : null;
    }

    internal static bool TryGetMetadataValue(IDictionary<string, string>? metadata, string key, out string? value)
    {
        if (metadata is null || metadata.Count == 0)
        {
            value = null;
            return false;
        }

        if (metadata.TryGetValue(key, out value))
        {
            return true;
        }

        foreach (KeyValuePair<string, string> kvp in metadata)
        {
            if (string.Equals(kvp.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                value = kvp.Value;
                return true;
            }
        }

        value = null;
        return false;
    }

    internal static string FormatTagEquality(string tagKey, string value)
    {
#if NET
        string escaped = value.Replace("'", "''", StringComparison.Ordinal);
#else
        string escaped = value.Replace("'", "''");
#endif
        return $"\"{tagKey}\" = '{escaped}'";
    }
}
