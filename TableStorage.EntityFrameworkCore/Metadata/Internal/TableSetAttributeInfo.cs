using System.Collections.Concurrent;

namespace TableStorage.EntityFrameworkCore.Metadata.Internal;

internal sealed class TableSetAttributeInfo(
    string? partitionKey,
    string? rowKey,
    bool trackChanges,
    bool disableTables,
    bool supportBlobs)
{
    private const string TableSetAttributeFullName = "TableStorage.TableSetAttribute";

    private static readonly ConcurrentDictionary<Type, TableSetAttributeInfo?> s_cache = new();

    public string? PartitionKey { get; } = partitionKey;

    public string? RowKey { get; } = rowKey;

    public bool TrackChanges { get; } = trackChanges;

    public bool DisableTables { get; } = disableTables;

    public bool SupportBlobs { get; } = supportBlobs;

    public string EffectivePartitionKey => string.IsNullOrEmpty(PartitionKey) ? ModelInfo.DefaultPartitionKey : PartitionKey;

    public string EffectiveRowKey => string.IsNullOrEmpty(RowKey) ? ModelInfo.DefaultRowKey : RowKey;

    public static TableSetAttributeInfo? Find(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);

        return s_cache.GetOrAdd(type, Create);
    }

    private static TableSetAttributeInfo? Create(Type type)
    {
        foreach (object attribute in type.GetCustomAttributes(inherit: false))
        {
            Type attributeType = attribute.GetType();
            if (!string.Equals(attributeType.FullName, TableSetAttributeFullName, StringComparison.Ordinal))
            {
                continue;
            }

            string? partitionKey = attributeType.GetProperty(nameof(PartitionKey))?.GetValue(attribute) as string;
            string? rowKey = attributeType.GetProperty(nameof(RowKey))?.GetValue(attribute) as string;
            bool trackChanges = attributeType.GetProperty(nameof(TrackChanges))?.GetValue(attribute) is true;
            bool disableTables = attributeType.GetProperty(nameof(DisableTables))?.GetValue(attribute) is true;
            bool supportBlobs = attributeType.GetProperty(nameof(SupportBlobs))?.GetValue(attribute) is true;

            return new TableSetAttributeInfo(partitionKey, rowKey, trackChanges, disableTables, supportBlobs);
        }

        return null;
    }
}
