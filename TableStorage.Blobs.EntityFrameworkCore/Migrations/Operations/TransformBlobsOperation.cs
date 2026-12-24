using Azure.Storage.Blobs;
using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Transforms blobs in an Azure Blob Storage container using a custom callback.
/// </summary>
public sealed class TransformBlobsOperation : StorageMigrationOperation
{
    public TransformBlobsOperation(
        string containerName,
        Func<BlobClient, CancellationToken, Task> transform,
        string? prefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentNullException.ThrowIfNull(transform);

        ContainerName = containerName;
        Transform = transform;
        Prefix = prefix;
    }

    public string ContainerName { get; }

    public Func<BlobClient, CancellationToken, Task> Transform { get; }

    public string? Prefix { get; }
}
