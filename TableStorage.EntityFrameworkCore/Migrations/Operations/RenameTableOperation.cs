namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Renames an Azure Table Storage table by copying its entities to a new table and deleting the old table.
/// </summary>
public sealed class RenameTableOperation : StorageMigrationOperation
{
    public RenameTableOperation(string oldTableName, string newTableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldTableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newTableName);

        if (string.Equals(oldTableName, newTableName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Old and new table names must differ.", nameof(newTableName));
        }

        OldTableName = oldTableName;
        NewTableName = newTableName;
    }

    public string OldTableName { get; }

    public string NewTableName { get; }
}