using Azure.Storage.Blobs.Models;
using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Updates blob metadata for blobs in an Azure Blob Storage container.
/// Returning <see langword="null"/> from <see cref="MetadataUpdater"/> skips updating the blob.
/// </summary>
public sealed class UpdateBlobMetadataOperation : StorageMigrationOperation
{
    public UpdateBlobMetadataOperation(
        string containerName,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> metadataUpdater,
        string? prefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentNullException.ThrowIfNull(metadataUpdater);

        ContainerName = containerName;
        MetadataUpdater = metadataUpdater;
        Prefix = prefix;
    }

    public string ContainerName { get; }

    public Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> MetadataUpdater { get; }

    public string? Prefix { get; }
}
