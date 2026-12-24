namespace TableStorage.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Adds a property with a default value to matching entities in an Azure Table Storage table.
/// </summary>
public sealed class AddEntityPropertyOperation : StorageMigrationOperation
{
    public AddEntityPropertyOperation(
        string tableName,
        string propertyName,
        object? defaultValue,
        bool overwriteExisting = false,
        string? filter = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);
        ArgumentException.ThrowIfNullOrWhiteSpace(propertyName);

        TableName = tableName;
        PropertyName = propertyName;
        DefaultValue = defaultValue;
        OverwriteExisting = overwriteExisting;
        Filter = filter;
    }

    public string TableName { get; }

    public string PropertyName { get; }

    public object? DefaultValue { get; }

    public bool OverwriteExisting { get; }

    public string? Filter { get; }
}