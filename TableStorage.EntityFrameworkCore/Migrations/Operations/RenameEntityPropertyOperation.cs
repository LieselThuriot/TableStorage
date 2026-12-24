namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Renames a property on matching entities in an Azure Table Storage table.
/// </summary>
public sealed class RenameEntityPropertyOperation : StorageMigrationOperation
{
    public RenameEntityPropertyOperation(
        string tableName,
        string oldPropertyName,
        string newPropertyName,
        string? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(oldPropertyName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newPropertyName);

        if (string.Equals(oldPropertyName, newPropertyName, StringComparison.Ordinal))
        {
            throw new ArgumentException("Old and new property names must differ.", nameof(newPropertyName));
        }

        TableName = tableName;
        OldPropertyName = oldPropertyName;
        NewPropertyName = newPropertyName;
        Filter = filter;
    }

    public string TableName { get; }

    public string OldPropertyName { get; }

    public string NewPropertyName { get; }

    public string? Filter { get; }
}