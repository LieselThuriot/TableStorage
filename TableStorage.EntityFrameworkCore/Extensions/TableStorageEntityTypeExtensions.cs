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

        return FindHierarchyAnnotation(entityType, TableStorageAnnotationNames.StorageKind);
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

        return FindHierarchyAnnotation(entityType, TableStorageAnnotationNames.TableName)
            ?? entityType.GetRootType().ShortName();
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

        IReadOnlyEntityType rootType = entityType.GetRootType();
        return FindHierarchyAnnotation(entityType, TableStorageAnnotationNames.PartitionKeyProperty)
            ?? TableSetAttributeInfo.Find(entityType.ClrType)?.EffectivePartitionKey
            ?? (!ReferenceEquals(rootType, entityType) ? TableSetAttributeInfo.Find(rootType.ClrType)?.EffectivePartitionKey : null)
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

        IReadOnlyEntityType rootType = entityType.GetRootType();
        return FindHierarchyAnnotation(entityType, TableStorageAnnotationNames.RowKeyProperty)
            ?? TableSetAttributeInfo.Find(entityType.ClrType)?.EffectiveRowKey
            ?? (!ReferenceEquals(rootType, entityType) ? TableSetAttributeInfo.Find(rootType.ClrType)?.EffectiveRowKey : null)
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

    public static bool IsTphHierarchy(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.BaseType is not null || entityType.GetDerivedTypes().Any();
    }

    public static ModelInfo GetModelInfo(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return new ModelInfo(
            entityType.GetPartitionKeyPropertyName(),
            entityType.GetRowKeyPropertyName(),
            entityType.ClrType);
    }

    private static string? FindHierarchyAnnotation(IReadOnlyEntityType entityType, string annotationName)
    {
        for (IReadOnlyEntityType? current = entityType; current is not null; current = current.BaseType)
        {
            if (current[annotationName] is string value)
            {
                return value;
            }
        }

        return null;
    }
}
