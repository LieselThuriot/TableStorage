using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;
using TableStorage.Blobs.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Azure Blob Storage migration operations for <see cref="StorageMigrationBuilder"/>.
/// </summary>
public static class BlobStorageMigrationBuilderExtensions
{
    public static StorageMigrationBuilder CreateBlobContainer(
        this StorageMigrationBuilder builder,
        string containerName,
        PublicAccessType publicAccessType = PublicAccessType.None)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new CreateBlobContainerOperation(containerName, publicAccessType));
    }

    public static StorageMigrationBuilder CreateBlobContainer<TEntity>(
        this StorageMigrationBuilder builder,
        PublicAccessType publicAccessType = PublicAccessType.None)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveBlobEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new CreateBlobContainerOperation(entityType.GetBlobContainerName(), publicAccessType));
    }

    public static StorageMigrationBuilder CreateBlobContainersForModel(
        this StorageMigrationBuilder builder,
        PublicAccessType publicAccessType = PublicAccessType.None)
    {
        ArgumentNullException.ThrowIfNull(builder);

        HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
        List<string> containerNames = [];

        foreach (IEntityType entityType in builder.Model.GetEntityTypes())
        {
            if (!BlobStorageEntityTypeValidator.Instance.CanHandle(entityType))
            {
                continue;
            }

            string containerName = entityType.GetBlobContainerName();
            if (seen.Add(containerName))
            {
                containerNames.Add(containerName);
            }
        }

        containerNames.Sort(StringComparer.Ordinal);

        foreach (string containerName in containerNames)
        {
            _ = builder.AddOperation(new CreateBlobContainerOperation(containerName, publicAccessType));
        }

        return builder;
    }

    public static StorageMigrationBuilder DeleteBlobContainer(this StorageMigrationBuilder builder, string containerName)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new DeleteBlobContainerOperation(containerName));
    }

    public static StorageMigrationBuilder DeleteBlobContainer<TEntity>(this StorageMigrationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveBlobEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new DeleteBlobContainerOperation(entityType.GetBlobContainerName()));
    }

    /// <remarks>
    /// Azure Blob Storage has no native container copy API, so this streams every blob from the source container to the target container.
    /// It is best suited for small-to-medium containers; use AzCopy or an offline job for large datasets.
    /// </remarks>
    public static StorageMigrationBuilder CopyBlobContainer(
        this StorageMigrationBuilder builder,
        string sourceContainerName,
        string targetContainerName,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new CopyBlobContainerOperation(sourceContainerName, targetContainerName, overwrite));
    }

    /// <remarks>
    /// Azure Blob Storage has no native container rename API, so this copies every blob to the new container before deleting the old one.
    /// It is best suited for small-to-medium containers; use AzCopy or an offline job for large datasets.
    /// </remarks>
    public static StorageMigrationBuilder RenameBlobContainer(
        this StorageMigrationBuilder builder,
        string oldContainerName,
        string newContainerName)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new RenameBlobContainerOperation(oldContainerName, newContainerName));
    }

    public static StorageMigrationBuilder UpdateBlobTags(
        this StorageMigrationBuilder builder,
        string containerName,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> tagUpdater,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new UpdateBlobTagsOperation(containerName, tagUpdater, prefix));
    }

    public static StorageMigrationBuilder UpdateBlobTags<TEntity>(
        this StorageMigrationBuilder builder,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> tagUpdater,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveBlobEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new UpdateBlobTagsOperation(entityType.GetBlobContainerName(), tagUpdater, prefix));
    }

    public static StorageMigrationBuilder UpdateBlobMetadata(
        this StorageMigrationBuilder builder,
        string containerName,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> metadataUpdater,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new UpdateBlobMetadataOperation(containerName, metadataUpdater, prefix));
    }

    public static StorageMigrationBuilder UpdateBlobMetadata<TEntity>(
        this StorageMigrationBuilder builder,
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> metadataUpdater,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveBlobEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new UpdateBlobMetadataOperation(entityType.GetBlobContainerName(), metadataUpdater, prefix));
    }

    public static StorageMigrationBuilder TransformBlobs(
        this StorageMigrationBuilder builder,
        string containerName,
        Func<BlobClient, CancellationToken, Task> transform,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new TransformBlobsOperation(containerName, transform, prefix));
    }

    public static StorageMigrationBuilder TransformBlobs<TEntity>(
        this StorageMigrationBuilder builder,
        Func<BlobClient, CancellationToken, Task> transform,
        string? prefix = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveBlobEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new TransformBlobsOperation(entityType.GetBlobContainerName(), transform, prefix));
    }

    private static IEntityType ResolveBlobEntityType(IModel model, Type clrType)
    {
        IEntityType entityType = model.FindEntityType(clrType)
            ?? throw new InvalidOperationException(
                $"The entity type '{clrType.Name}' was not found in the current EF Core model.");

        if (!BlobStorageEntityTypeValidator.Instance.CanHandle(entityType))
        {
            throw new InvalidOperationException(
                $"The entity type '{entityType.DisplayName()}' is configured with storage kind '{entityType.GetStorageKind()}' and is not an Azure Blob Storage entity.");
        }

        return entityType;
    }
}
