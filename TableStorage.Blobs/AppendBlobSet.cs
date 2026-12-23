using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;

namespace TableStorage;

public class AppendBlobSet<T> : BaseBlobSet<T, AppendBlobClient>
    where T : IBlobEntity
{
    internal AppendBlobSet(BlobStorageFactory factory, string tableName, BlobOptions options, Func<Type, ModelInfo> infoProvider, IReadOnlyCollection<string> tags)
        : base(factory, tableName, options, infoProvider, tags)
    {
    }

    protected internal override AppendBlobClient GetClient(BlobContainerClient containerClient, string id) => containerClient.GetAppendBlobClient(id);

    private static async Task<ETag?> AppendInternalAsync(AppendBlobClient client, Stream stream, CancellationToken cancellationToken, ETag? ifMatch = null)
    {
        if (stream.Length == 0)
        {
            return null;
        }

        ETag? currentETag = ifMatch;
        int maxBlockSize = client.AppendBlobMaxAppendBlockBytes;
        if (maxBlockSize > stream.Length)
        {
            AppendBlobRequestConditions? conditions = currentETag.HasValue
                ? new AppendBlobRequestConditions { IfMatch = currentETag }
                : null;
            Response<BlobAppendInfo> response = await client.AppendBlockAsync(stream, conditions: conditions, cancellationToken: cancellationToken);
            return response.Value.ETag;
        }

        ETag? etag = null;
        byte[] buffer = new byte[maxBlockSize];
        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer, 0, maxBlockSize, cancellationToken)) > 0)
        {
#if NET
            await using var data = BinaryData.FromBytes(buffer.AsMemory(0, bytesRead)).ToStream();
#else
            using var data = BinaryData.FromBytes(buffer.AsMemory(0, bytesRead)).ToStream();
#endif
            AppendBlobRequestConditions? conditions = currentETag.HasValue
                ? new AppendBlobRequestConditions { IfMatch = currentETag }
                : null;
            Response<BlobAppendInfo> response = await client.AppendBlockAsync(data, conditions: conditions, cancellationToken: cancellationToken);
            etag = response.Value.ETag;
            if (currentETag.HasValue)
            {
                currentETag = etag;
            }
        }

        return etag;
    }

    private static ETag? AppendInternalSync(AppendBlobClient client, Stream stream, ETag? ifMatch = null)
    {
        if (stream.Length == 0)
        {
            return null;
        }

        ETag? currentETag = ifMatch;
        int maxBlockSize = client.AppendBlobMaxAppendBlockBytes;
        if (maxBlockSize > stream.Length)
        {
            AppendBlobRequestConditions? conditions = currentETag.HasValue
                ? new AppendBlobRequestConditions { IfMatch = currentETag }
                : null;
            Response<BlobAppendInfo> response = client.AppendBlock(stream, conditions: conditions);
            return response.Value.ETag;
        }

        ETag? etag = null;
        byte[] buffer = new byte[maxBlockSize];
        int bytesRead;
        while ((bytesRead = stream.Read(buffer, 0, maxBlockSize)) > 0)
        {
            using var data = BinaryData.FromBytes(buffer.AsMemory(0, bytesRead)).ToStream();
            AppendBlobRequestConditions? conditions = currentETag.HasValue
                ? new AppendBlobRequestConditions { IfMatch = currentETag }
                : null;
            Response<BlobAppendInfo> response = client.AppendBlock(data, conditions: conditions);
            etag = response.Value.ETag;
            if (currentETag.HasValue)
            {
                currentETag = etag;
            }
        }

        return etag;
    }

    public async Task AppendAsync(string partitionKey, string rowKey, Stream stream, CancellationToken cancellationToken = default)
    {
        AppendBlobClient client = await GetClient(partitionKey, rowKey);
        _ = await AppendInternalAsync(client, stream, cancellationToken);
    }

    protected override async Task Upload(AppendBlobClient blob, T entity, CancellationToken cancellationToken)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        AppendBlobCreateOptions? options = null;

        if (metadata is not null || tags is not null)
        {
            options = new()
            {
                Metadata = metadata,
                Tags = tags
            };
        }

        await blob.CreateAsync(options, cancellationToken);
#if NET
        await using Stream stream = data.ToStream();
#else
        using Stream stream = data.ToStream();
#endif
        _ = await AppendInternalAsync(blob, stream, cancellationToken);
    }

    protected override async Task<ETag> UploadWithConditionsAsync(AppendBlobClient blob, T entity, BlobRequestConditions conditions, CancellationToken cancellationToken)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        AppendBlobCreateOptions options = new()
        {
            Conditions = new AppendBlobRequestConditions
            {
                IfMatch = conditions.IfMatch,
                IfNoneMatch = conditions.IfNoneMatch
            },
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> createResponse = await blob.CreateAsync(options, cancellationToken);
#if NET
        await using Stream stream = data.ToStream();
#else
        using Stream stream = data.ToStream();
#endif
        ETag? appendETag = await AppendInternalAsync(blob, stream, cancellationToken, createResponse.Value.ETag);
        return appendETag ?? createResponse.Value.ETag;
    }

    protected override ETag UploadWithConditions(AppendBlobClient blob, T entity, BlobRequestConditions conditions)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        AppendBlobCreateOptions options = new()
        {
            Conditions = new AppendBlobRequestConditions
            {
                IfMatch = conditions.IfMatch,
                IfNoneMatch = conditions.IfNoneMatch
            },
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> createResponse = blob.Create(options);
        using Stream stream = data.ToStream();
        ETag? appendETag = AppendInternalSync(blob, stream, createResponse.Value.ETag);
        return appendETag ?? createResponse.Value.ETag;
    }
}