namespace TableStorage;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false)]
public sealed class TableDiscriminatorAttribute : Attribute
{
    public TableDiscriminatorAttribute(TableDiscriminatorMode mode)
    {
        Mode = mode;
    }

    public TableDiscriminatorAttribute(string columnName)
    {
#if NET
        ArgumentException.ThrowIfNullOrWhiteSpace(columnName);
#else
        if (columnName is null)
        {
            throw new ArgumentNullException(nameof(columnName));
        }

        if (string.IsNullOrWhiteSpace(columnName))
        {
            throw new ArgumentException("Value cannot be null, empty, or whitespace.", nameof(columnName));
        }
#endif
        ColumnName = columnName;
    }

    public TableDiscriminatorMode? Mode { get; }

    public string? ColumnName { get; }
}
