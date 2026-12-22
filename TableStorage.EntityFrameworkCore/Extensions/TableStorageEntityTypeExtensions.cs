using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Metadata.Internal;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageEntityTypeExtensions
{
    public static string? GetStorageKind(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType[TableStorageAnnotationNames.StorageKind] as string;
    }

    public static void SetStorageKind(this IMutableEntityType entityType, string? storageKind)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.StorageKind, storageKind);
    }

    public static string? SetStorageKind(this IConventionEntityType entityType, string? storageKind, bool fromDataAnnotation = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.StorageKind, storageKind, fromDataAnnotation)?.Value as string;
    }

    public static string GetTableName(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return (entityType[TableStorageAnnotationNames.TableName] as string) ?? entityType.ShortName();
    }

    public static void SetTableName(this IMutableEntityType entityType, string? tableName)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.TableName, tableName);
    }

    public static string? SetTableName(this IConventionEntityType entityType, string? tableName, bool fromDataAnnotation = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.TableName, tableName, fromDataAnnotation)?.Value as string;
    }

    public static string GetPartitionKeyPropertyName(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return (entityType[TableStorageAnnotationNames.PartitionKeyProperty] as string)
            ?? TableSetAttributeInfo.Find(entityType.ClrType)?.EffectivePartitionKey
            ?? ModelInfo.DefaultPartitionKey;
    }

    public static void SetPartitionKeyPropertyName(this IMutableEntityType entityType, string? propertyName)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.PartitionKeyProperty, propertyName);
    }

    public static string? SetPartitionKeyPropertyName(this IConventionEntityType entityType, string? propertyName, bool fromDataAnnotation = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.PartitionKeyProperty, propertyName, fromDataAnnotation)?.Value as string;
    }

    public static string GetRowKeyPropertyName(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return (entityType[TableStorageAnnotationNames.RowKeyProperty] as string)
            ?? TableSetAttributeInfo.Find(entityType.ClrType)?.EffectiveRowKey
            ?? ModelInfo.DefaultRowKey;
    }

    public static void SetRowKeyPropertyName(this IMutableEntityType entityType, string? propertyName)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.RowKeyProperty, propertyName);
    }

    public static string? SetRowKeyPropertyName(this IConventionEntityType entityType, string? propertyName, bool fromDataAnnotation = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.RowKeyProperty, propertyName, fromDataAnnotation)?.Value as string;
    }

    public static ModelInfo GetModelInfo(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return new ModelInfo(
            entityType.GetPartitionKeyPropertyName(),
            entityType.GetRowKeyPropertyName(),
            entityType.ClrType);
    }
}
