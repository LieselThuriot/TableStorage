namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Removes a property from matching entities in an Azure Table Storage table.
/// </summary>
public sealed class RemoveEntityPropertyOperation : StorageMigrationOperation
{
    public RemoveEntityPropertyOperation(string tableName, string propertyName, string? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);

        TableName = tableName;
        PropertyName = propertyName;
        Filter = filter;
    }

    public string TableName { get; }

    public string PropertyName { get; }

    public string? Filter { get; }
}