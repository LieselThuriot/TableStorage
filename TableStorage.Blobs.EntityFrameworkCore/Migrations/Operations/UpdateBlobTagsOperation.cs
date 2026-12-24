using Azure.Storage.Blobs.Models;
using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Updates blob index tags for blobs in an Azure Blob Storage container.
/// Returning <see langword="null"/> from <see cref="TagUpdater"/> skips updating the blob.
/// </summary>
public sealed class UpdateBlobTagsOperation : StorageMigrationOperation
{
    public UpdateBlobTagsOperation(
        string containerName,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> tagUpdater,
        string? prefix = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);
        ArgumentNullException.ThrowIfNull(tagUpdater);

        ContainerName = containerName;
        TagUpdater = tagUpdater;
        Prefix = prefix;
    }

    public string ContainerName { get; }

    public Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> TagUpdater { get; }

    public string? Prefix { get; }
}
