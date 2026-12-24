using Azure.Data.Tables;

namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Seeds entities into an Azure Table Storage table.
/// </summary>
public sealed class SeedEntitiesOperation : StorageMigrationOperation
{
    public SeedEntitiesOperation(string tableName, IReadOnlyList<TableEntity> entities, bool upsert = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentNullException.ThrowIfNull(entities);

        List<TableEntity> copy = [with(entities.Count)];
        foreach (TableEntity entity in entities)
        {
            if (entity is null)
            {
                throw new ArgumentException("Entities collection cannot contain null elements.", nameof(entities));
            }

            copy.Add(entity);
        }

        TableName = tableName;
        Entities = copy;
        Upsert = upsert;
    }

    public string TableName { get; }

    public IReadOnlyList<TableEntity> Entities { get; }

    public bool Upsert { get; }
}