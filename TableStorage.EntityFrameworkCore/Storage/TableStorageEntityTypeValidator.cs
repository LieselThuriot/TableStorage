using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Metadata.Internal;

namespace TableStorage.EntityFrameworkCore.Storage;

public sealed class TableStorageEntityTypeValidator : IStorageModelValidator
{
    internal static TableStorageEntityTypeValidator Instance { get; } = new();

    public string StorageKind => TableStorageAnnotationNames.TableKind;

    public bool CanHandle(IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        string? storageKind = entityType.GetStorageKind();
        return storageKind is null || string.Equals(storageKind, TableStorageAnnotationNames.TableKind, StringComparison.Ordinal);
    }

    public void ValidateEntityType(IEntityType entityType, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(logger);

        Type clrType = entityType.ClrType;
        IEntityType rootType = entityType.GetRootType();
        bool isAbstractHierarchyBase = clrType.IsAbstract && entityType.GetDerivedTypes().Any();

        if (!isAbstractHierarchyBase)
        {
            TableSetAttributeInfo attributeInfo = TableSetAttributeInfo.Find(clrType)
                ?? throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' must be decorated with [TableSet] to be used with TableStorage.EntityFrameworkCore.");

            if (attributeInfo.DisableTables)
            {
                throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' has DisableTables = true on [TableSet] and cannot be mapped to Azure Table Storage.");
            }

            if (!typeof(ITableEntity).IsAssignableFrom(clrType))
            {
                throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' must implement '{nameof(ITableEntity)}'. Ensure the class is declared partial and the TableStorage source generator is active.");
            }

            if (clrType.GetConstructor(Type.EmptyTypes) is null)
            {
                throw new InvalidOperationException(
                    $"The entity type '{entityType.DisplayName()}' must have a public parameterless constructor.");
            }

            if (entityType.BaseType is not null)
            {
                string rootPartitionKey = rootType.GetPartitionKeyPropertyName();
                if (!string.Equals(attributeInfo.EffectivePartitionKey, rootPartitionKey, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The entity type '{entityType.DisplayName()}' defines PartitionKey '{attributeInfo.EffectivePartitionKey}', which disagrees with the TPH hierarchy root '{rootType.DisplayName()}' PartitionKey '{rootPartitionKey}'.");
                }

                string rootRowKey = rootType.GetRowKeyPropertyName();
                if (!string.Equals(attributeInfo.EffectiveRowKey, rootRowKey, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        $"The entity type '{entityType.DisplayName()}' defines RowKey '{attributeInfo.EffectiveRowKey}', which disagrees with the TPH hierarchy root '{rootType.DisplayName()}' RowKey '{rootRowKey}'.");
                }
            }
        }

        string expectedPartitionKey = rootType.GetPartitionKeyPropertyName();
        string expectedRowKey = rootType.GetRowKeyPropertyName();
        IKey? primaryKey = rootType.FindPrimaryKey();

        if (primaryKey is null
            || primaryKey.Properties.Count != 2
            || !string.Equals(primaryKey.Properties[0].Name, expectedPartitionKey, StringComparison.Ordinal)
            || !string.Equals(primaryKey.Properties[1].Name, expectedRowKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The entity type '{entityType.DisplayName()}' must have a composite primary key consisting of ('{expectedPartitionKey}', '{expectedRowKey}').");
        }
    }
}
