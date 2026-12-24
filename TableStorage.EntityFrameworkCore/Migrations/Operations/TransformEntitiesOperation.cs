using Azure.Data.Tables;

namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Transforms matching entities in an Azure Table Storage table using a callback.
/// Returning <see langword="null"/> skips updating the entity.
/// </summary>
public sealed class TransformEntitiesOperation : StorageMigrationOperation
{
    public TransformEntitiesOperation(
        string tableName,
        Func<TableEntity, TableEntity?> transform,
        string? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(transform);

        TableName = tableName;
        Transform = transform;
        Filter = filter;
    }

    public string TableName { get; }

    public Func<TableEntity, TableEntity?> Transform { get; }

    public string? Filter { get; }
}