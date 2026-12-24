namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Deletes an Azure Table Storage table if it exists.
/// </summary>
public sealed class DeleteTableOperation : StorageMigrationOperation
{
    public DeleteTableOperation(string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        TableName = tableName;
    }

    public string TableName { get; }
}