namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Copies all entities from one Azure Table Storage table to another.
/// </summary>
public sealed class CopyTableOperation : StorageMigrationOperation
{
    public CopyTableOperation(string sourceTableName, string targetTableName, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceTableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetTableName);

        if (string.Equals(sourceTableName, targetTableName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Source and target table names must differ.", nameof(targetTableName));
        }

        SourceTableName = sourceTableName;
        TargetTableName = targetTableName;
        Overwrite = overwrite;
    }

    public string SourceTableName { get; }

    public string TargetTableName { get; }

    public bool Overwrite { get; }
}