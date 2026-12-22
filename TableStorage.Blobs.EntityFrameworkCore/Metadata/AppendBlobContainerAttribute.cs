namespace TableStorage.Blobs.EntityFrameworkCore;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false)]
public sealed class AppendBlobContainerAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
}