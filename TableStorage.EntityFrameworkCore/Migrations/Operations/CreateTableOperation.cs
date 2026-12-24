namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Creates an Azure Table Storage table if it does not already exist.
/// </summary>
public sealed class CreateTableOperation : StorageMigrationOperation
{
    public CreateTableOperation(string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        TableName = tableName;
    }

    public string TableName { get; }
}