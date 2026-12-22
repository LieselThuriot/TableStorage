namespace TableStorage.EntityFrameworkCore;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false)]
public sealed class TableDiscriminatorAttribute : Attribute
{
    public TableDiscriminatorAttribute(TableDiscriminatorMode mode)
    {
        Mode = mode;
    }

    public TableDiscriminatorAttribute(string columnName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
        ColumnName = columnName;
    }

    public TableDiscriminatorMode? Mode { get; }

    public string? ColumnName { get; }
}
