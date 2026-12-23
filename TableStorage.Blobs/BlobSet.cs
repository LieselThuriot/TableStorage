using Azure.Storage.Blobs.Models;

namespace TableStorage;

public class BlobSet<T> : BaseBlobSet<T, BlobClient>
    where T : IBlobEntity
{
    internal BlobSet(BlobStorageFactory factory, string tableName, BlobOptions options, Func<Type, ModelInfo> infoProvider, IReadOnlyCollection<string> tags)
        : base(factory, tableName, options, infoProvider, tags)
    {
    }

    protected internal override BlobClient GetClient(BlobContainerClient containerClient, string id) => containerClient.GetBlobClient(id);

    protected override Task Upload(BlobClient blob, T entity, CancellationToken cancellationToken)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        BlobUploadOptions? options = null;

        if (metadata is not null || tags is not null)
        {
            options = new()
            {
                Metadata = metadata,
                Tags = tags
            };
        }

        return blob.UploadAsync(data, options, cancellationToken);
    }

    protected override async Task<ETag> UploadWithConditionsAsync(BlobClient blob, T entity, BlobRequestConditions conditions, CancellationToken cancellationToken)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        BlobUploadOptions options = new()
        {
            Conditions = conditions,
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> response = await blob.UploadAsync(data, options, cancellationToken);
        return response.Value.ETag;
    }

    protected override ETag UploadWithConditions(BlobClient blob, T entity, BlobRequestConditions conditions)
    {
        BinaryData data = SerializeEntity(entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags);

        BlobUploadOptions options = new()
        {
            Conditions = conditions,
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> response = blob.Upload(data, options);
        return response.Value.ETag;
    }
}