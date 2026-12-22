namespace TableStorage.Blobs.EntityFrameworkCore;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = false)]
public sealed class BlobContainerAttribute(string? name = null) : Attribute
{
    public string? Name { get; } = name;
}