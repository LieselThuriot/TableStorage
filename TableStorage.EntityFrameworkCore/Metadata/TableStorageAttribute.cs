namespace TableStorage.EntityFrameworkCore;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false)]
public sealed class TableStorageAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
}