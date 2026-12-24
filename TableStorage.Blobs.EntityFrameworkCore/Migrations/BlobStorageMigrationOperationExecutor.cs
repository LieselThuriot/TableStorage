using Azure;
using Azure.Storage;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;
using TableStorage.Blobs.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations;

/// <summary>
/// Executes Azure Blob Storage migration operations.
/// </summary>
public sealed class BlobStorageMigrationOperationExecutor : IStorageMigrationOperationExecutor
{
    private const int MinCopyBlockSize = 8 * 1024 * 1024;
    private const int MaxBlocksPerBlob = 50_000;

    private readonly BlobStorageClientProvider _clientProvider;

    public BlobStorageMigrationOperationExecutor(BlobStorageClientProvider clientProvider)
    {
        ArgumentNullException.ThrowIfNull(clientProvider);

        _clientProvider = clientProvider;
    }

    public bool CanExecute(StorageMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return operation is CreateBlobContainerOperation
            or DeleteBlobContainerOperation
            or CopyBlobContainerOperation
            or RenameBlobContainerOperation
            or UpdateBlobTagsOperation
            or UpdateBlobMetadataOperation
            or TransformBlobsOperation;
    }

    public Task ExecuteAsync(StorageMigrationOperation operation, StorageMigrationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        BlobServiceClient serviceClient = _clientProvider.GetRequiredServiceClient();

        return operation switch
        {
            CreateBlobContainerOperation createContainer => CreateContainerAsync(serviceClient, createContainer.ContainerName, createContainer.PublicAccessType, metadata: null, cancellationToken),
            DeleteBlobContainerOperation deleteContainer => DeleteContainerAsync(serviceClient, deleteContainer.ContainerName, cancellationToken),
            CopyBlobContainerOperation copyContainer => CopyContainerAsync(serviceClient, copyContainer.SourceContainerName, copyContainer.TargetContainerName, copyContainer.Overwrite, cancellationToken),
            RenameBlobContainerOperation renameContainer => ExecuteRenameContainerAsync(serviceClient, renameContainer, cancellationToken),
            UpdateBlobTagsOperation updateTags => ExecuteUpdateBlobTagsAsync(serviceClient, updateTags, cancellationToken),
            UpdateBlobMetadataOperation updateMetadata => ExecuteUpdateBlobMetadataAsync(serviceClient, updateMetadata, cancellationToken),
            TransformBlobsOperation transformBlobs => ExecuteTransformBlobsAsync(serviceClient, transformBlobs, cancellationToken),
            _ => throw new NotSupportedException($"The migration operation '{operation.GetType().Name}' is not supported by '{nameof(BlobStorageMigrationOperationExecutor)}'.")
        };
    }

    private static async Task CreateContainerAsync(
        BlobServiceClient serviceClient,
        string containerName,
        PublicAccessType publicAccessType,
        IDictionary<string, string>? metadata,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await serviceClient.CreateBlobContainerAsync(containerName, publicAccessType, metadata, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode == BlobErrorCode.ContainerAlreadyExists)
        {
            // Container already exists.
        }
    }

    private static async Task DeleteContainerAsync(BlobServiceClient serviceClient, string containerName, CancellationToken cancellationToken)
    {
        try
        {
            _ = await serviceClient.DeleteBlobContainerAsync(containerName, cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Container did not exist.
        }
    }

    private static async Task CopyContainerAsync(
        BlobServiceClient serviceClient,
        string sourceContainerName,
        string targetContainerName,
        bool overwrite,
        CancellationToken cancellationToken)
    {
        BlobContainerClient sourceContainer = serviceClient.GetBlobContainerClient(sourceContainerName);
        BlobContainerClient targetContainer = serviceClient.GetBlobContainerClient(targetContainerName);

        BlobContainerProperties containerProperties = await sourceContainer.GetPropertiesAsync(cancellationToken: cancellationToken);
        PublicAccessType publicAccessType = containerProperties.PublicAccess ?? PublicAccessType.None;
        await CreateContainerAsync(serviceClient, targetContainerName, publicAccessType, CloneNonEmpty(containerProperties.Metadata), cancellationToken);

        await foreach (BlobItem item in sourceContainer.GetBlobsAsync(BlobTraits.Tags, BlobStates.None, cancellationToken: cancellationToken))
        {
            if (item.Properties.BlobType == BlobType.Page)
            {
                throw new NotSupportedException(
                    $"Blob '{item.Name}' in container '{sourceContainerName}' is a page blob, which can't be copied by a migration.");
            }

            BlobClient sourceBlob = sourceContainer.GetBlobClient(item.Name);
            BlobProperties properties = await sourceBlob.GetPropertiesAsync(cancellationToken: cancellationToken);
            BlobHttpHeaders? headers = BuildHttpHeaders(properties);
            Dictionary<string, string>? metadata = CloneNonEmpty(properties.Metadata);
            Dictionary<string, string>? tags = CloneNonEmpty(item.Tags);
            int blockSize = GetCopyBlockSize(properties.ContentLength);

            BlobOpenReadOptions readOptions = new(allowModifications: false)
            {
                Conditions = new BlobRequestConditions { IfMatch = properties.ETag }
            };
            await using Stream content = await sourceBlob.OpenReadAsync(readOptions, cancellationToken);

            if (item.Properties.BlobType == BlobType.Append)
            {
                AppendBlobClient targetAppend = targetContainer.GetAppendBlobClient(item.Name);
                AppendBlobCreateOptions createOptions = new()
                {
                    HttpHeaders = headers,
                    Metadata = metadata,
                    Tags = tags,
                    Conditions = overwrite ? null : new AppendBlobRequestConditions { IfNoneMatch = ETag.All }
                };

                Response<BlobContentInfo> createResponse = await targetAppend.CreateAsync(createOptions, cancellationToken);
                await AppendBlocksAsync(targetAppend, content, blockSize, createResponse.Value.ETag, cancellationToken);
            }
            else
            {
                BlobClient targetBlob = targetContainer.GetBlobClient(item.Name);
                BlobUploadOptions uploadOptions = new()
                {
                    HttpHeaders = headers,
                    Metadata = metadata,
                    Tags = tags,
                    Conditions = overwrite ? null : new BlobRequestConditions { IfNoneMatch = ETag.All },
                    TransferOptions = new StorageTransferOptions
                    {
                        InitialTransferSize = blockSize,
                        MaximumTransferSize = blockSize,
                        MaximumConcurrency = 1
                    }
                };

                _ = await targetBlob.UploadAsync(content, uploadOptions, cancellationToken);
            }
        }
    }

    private static async Task ExecuteRenameContainerAsync(
        BlobServiceClient serviceClient,
        RenameBlobContainerOperation operation,
        CancellationToken cancellationToken)
    {
        // The old container is deleted last, so only the new container is left when an earlier attempt already completed.
        if (!(await serviceClient.GetBlobContainerClient(operation.OldContainerName).ExistsAsync(cancellationToken)).Value)
        {
            if ((await serviceClient.GetBlobContainerClient(operation.NewContainerName).ExistsAsync(cancellationToken)).Value)
            {
                return;
            }

            throw new InvalidOperationException(
                $"Container '{operation.OldContainerName}' can't be renamed to '{operation.NewContainerName}', because neither container exists.");
        }

        await CopyContainerAsync(serviceClient, operation.OldContainerName, operation.NewContainerName, overwrite: true, cancellationToken);
        await DeleteContainerAsync(serviceClient, operation.OldContainerName, cancellationToken);
    }

    private static async Task ExecuteUpdateBlobTagsAsync(
        BlobServiceClient serviceClient,
        UpdateBlobTagsOperation operation,
        CancellationToken cancellationToken)
    {
        BlobContainerClient container = serviceClient.GetBlobContainerClient(operation.ContainerName);

        await foreach (BlobItem item in container.GetBlobsAsync(BlobTraits.Tags, BlobStates.None, prefix: operation.Prefix, cancellationToken: cancellationToken))
        {
            IDictionary<string, string>? updatedTags = operation.TagUpdater(item, CloneMutable(item.Tags));
            if (updatedTags is not null)
            {
                _ = await container.GetBlobClient(item.Name).SetTagsAsync(updatedTags, cancellationToken: cancellationToken);
            }
        }
    }

    private static async Task ExecuteUpdateBlobMetadataAsync(
        BlobServiceClient serviceClient,
        UpdateBlobMetadataOperation operation,
        CancellationToken cancellationToken)
    {
        BlobContainerClient container = serviceClient.GetBlobContainerClient(operation.ContainerName);

        await foreach (BlobItem item in container.GetBlobsAsync(BlobTraits.Metadata, BlobStates.None, prefix: operation.Prefix, cancellationToken: cancellationToken))
        {
            IDictionary<string, string>? updatedMetadata = operation.MetadataUpdater(item, CloneMutable(item.Metadata));
            if (updatedMetadata is not null)
            {
                _ = await container.GetBlobClient(item.Name).SetMetadataAsync(updatedMetadata, cancellationToken: cancellationToken);
            }
        }
    }

    private static async Task ExecuteTransformBlobsAsync(
        BlobServiceClient serviceClient,
        TransformBlobsOperation operation,
        CancellationToken cancellationToken)
    {
        BlobContainerClient container = serviceClient.GetBlobContainerClient(operation.ContainerName);

        await foreach (BlobItem item in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: operation.Prefix, cancellationToken: cancellationToken))
        {
            await operation.Transform(container.GetBlobClient(item.Name), cancellationToken);
        }
    }

    private static BlobHttpHeaders? BuildHttpHeaders(BlobProperties details)
    {
        if (details.ContentType is null
            && details.ContentEncoding is null
            && details.ContentLanguage is null
            && details.ContentDisposition is null
            && details.CacheControl is null)
        {
            return null;
        }

        return new BlobHttpHeaders
        {
            ContentType = details.ContentType,
            ContentEncoding = details.ContentEncoding,
            ContentLanguage = details.ContentLanguage,
            ContentDisposition = details.ContentDisposition,
            CacheControl = details.CacheControl
        };
    }

    private static Dictionary<string, string>? CloneNonEmpty(IDictionary<string, string>? source)
        => source is { Count: > 0 } ? new Dictionary<string, string>(source, StringComparer.Ordinal) : null;

    private static Dictionary<string, string> CloneMutable(IDictionary<string, string>? source)
        => source is not null ? new Dictionary<string, string>(source, StringComparer.Ordinal) : [with(StringComparer.Ordinal)];

    // Blocks only get larger when the blob would otherwise need more blocks than allowed.
    private static int GetCopyBlockSize(long contentLength)
        => (int)Math.Max(MinCopyBlockSize, (contentLength + MaxBlocksPerBlob - 1) / MaxBlocksPerBlob);

    private static async Task AppendBlocksAsync(
        AppendBlobClient client,
        Stream stream,
        int blockSize,
        ETag initialETag,
        CancellationToken cancellationToken)
    {
        ETag currentETag = initialETag;
        byte[] buffer = new byte[Math.Min(blockSize, client.AppendBlobMaxAppendBlockBytes)];
        int bytesRead;
        while ((bytesRead = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, cancellationToken)) > 0)
        {
            await using MemoryStream chunk = new(buffer, 0, bytesRead, writable: false);
            Response<BlobAppendInfo> response = await client.AppendBlockAsync(
                chunk,
                conditions: new AppendBlobRequestConditions { IfMatch = currentETag }, cancellationToken: cancellationToken);
            currentETag = response.Value.ETag;
        }
    }
}
