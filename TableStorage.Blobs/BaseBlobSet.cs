using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TableStorage.Linq;

namespace TableStorage;

internal readonly struct BlobId(string partitionKey, string rowKey)
{
    public string PartitionKey { get; } = partitionKey;
    public string RowKey { get; } = rowKey;

    internal static string Get(string partitionKey, string rowKey) =>
            $"{partitionKey ?? throw new ArgumentNullException(nameof(partitionKey))}/{rowKey ?? throw new ArgumentNullException(nameof(rowKey))}";

    internal static BlobId Parse(string id)
    {
        int lastSlash = id.LastIndexOf('/') + 1;
        string partitionKey = id.Substring(0, lastSlash - 1);
        string rowKey = id.Substring(lastSlash);
        return new(partitionKey, rowKey);
    }

    internal static BlobId Get(BlobBaseClient client) => Parse(client.Name);
}

public abstract class BaseBlobSet<T, TClient> : IStorageSet<T>
    where TClient : BlobBaseClient
    where T : IBlobEntity
{
    protected const string PartitionTagConstant = "partition";
    protected const string RowTagConstant = "row";

    internal Func<Type, ModelInfo> InfoProvider { get; }

    public string Name { get; }
    public Type Type => ModelInfo.EntityType;
    public string EntityType => ModelInfo.EntityType.Name;

    protected internal BlobOptions Options { get; }
    protected internal IReadOnlyCollection<string> Tags { get; }
    public ModelInfo ModelInfo { get; }
    public ModelInfo GetModelInfo<TType>() => InfoProvider(typeof(TType));

    internal LazyAsync<BlobContainerClient> ContainerClient { get; }
    internal Lazy<BlobContainerClient> SyncContainerClient { get; }

    internal BaseBlobSet(BlobStorageFactory factory, string tableName, BlobOptions options, Func<Type, ModelInfo> infoProvider, IReadOnlyCollection<string> tags)
        : this(new(() => factory.GetClient(tableName)), new(() => factory.GetClientSync(tableName)), tableName, options, infoProvider, tags)
    {
    }

    internal BaseBlobSet(
        LazyAsync<BlobContainerClient> containerClient,
        Lazy<BlobContainerClient> syncContainerClient,
        string tableName,
        BlobOptions options,
        Func<Type, ModelInfo> infoProvider,
        IReadOnlyCollection<string> tags)
    {
        InfoProvider = infoProvider;
        ModelInfo = infoProvider(typeof(T));
        Name = tableName;
        Options = options;
        Tags = tags;
        ContainerClient = containerClient;
        SyncContainerClient = syncContainerClient;
    }

    public virtual IFilteredBlobQueryable<TDerived> OfType<TDerived>()
        where TDerived : class, T
    {
        if (this is BaseBlobSet<TDerived, TClient> sameSet)
        {
            return BlobSetQueryHelper.CreateHelper(sameSet);
        }

        throw new NotSupportedException($"OfType<{typeof(TDerived).Name}>() is only supported on polymorphic blob set instances for '{typeof(T).Name}'.");
    }

    protected virtual (string PartitionKey, string RowKey) GetEntityKeys(T entity) => (entity.PartitionKey, entity.RowKey);

    protected Task<TClient> GetClient(T entity)
    {
        (string partitionKey, string rowKey) = GetEntityKeys(entity);
        return GetClient(partitionKey, rowKey);
    }

    protected Task<TClient> GetClient(string partitionKey, string rowKey)
    {
        string id = BlobId.Get(partitionKey, rowKey);
        return GetClient(id);
    }

    protected internal async Task<TClient> GetClient(string id)
    {
        var container = await ContainerClient;
        return GetClient(container, id);
    }

    protected TClient GetClientSync(T entity)
    {
        (string partitionKey, string rowKey) = GetEntityKeys(entity);
        return GetClientSync(partitionKey, rowKey);
    }

    protected TClient GetClientSync(string partitionKey, string rowKey)
    {
        string id = BlobId.Get(partitionKey, rowKey);
        return GetClientSync(id);
    }

    protected internal TClient GetClientSync(string id)
    {
        BlobContainerClient container = SyncContainerClient.Value;
        return GetClient(container, id);
    }

    protected internal abstract TClient GetClient(BlobContainerClient containerClient, string id);

    public async Task<T?> GetEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);

        if (!await blob.ExistsAsync(cancellationToken))
        {
            throw new KeyNotFoundException($"Entity with PartitionKey '{partitionKey}' and RowKey = '{rowKey}' was not found.");
        }

        return await DownloadAsync(blob, cancellationToken);
    }

    public async Task<T?> GetEntityOrDefaultAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        (bool _, T? result) = await TryGetEntityAsync(partitionKey, rowKey, cancellationToken);
        return result;
    }

    public async Task<(bool success, T? entity)> TryGetEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);

        if (!await blob.ExistsAsync(cancellationToken))
        {
            return (false, default);
        }

        T? result = await DownloadAsync(blob, cancellationToken);
        return (result is not null, result);
    }

    public async Task AddEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(entity);

        if (await blob.ExistsAsync(cancellationToken))
        {
            throw new InvalidOperationException("Entity already exists.");
        }

        await Upload(blob, entity, cancellationToken);
    }

    public async Task UpdateEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(entity);

        if (!await blob.ExistsAsync(cancellationToken))
        {
            throw new InvalidOperationException("Entity doesn't exist.");
        }

        await Upload(blob, entity, cancellationToken);
    }

    public async Task UpsertEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(entity);
        await Upload(blob, entity, cancellationToken);
    }

    public Task DeleteEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        (string partitionKey, string rowKey) = GetEntityKeys(entity);
        return DeleteEntityAsync(partitionKey, rowKey, cancellationToken);
    }

    public async Task DeleteEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);
        await blob.DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    public async Task DeleteAllEntitiesAsync(string partitionKey, CancellationToken cancellationToken = default)
    {
#if NET
        ArgumentNullException.ThrowIfNull(partitionKey);
#else
        if (partitionKey is null)
        {
            throw new ArgumentNullException(nameof(partitionKey));
        }
#endif

        BlobContainerClient container = await ContainerClient;

        string prefix = partitionKey + '/';

        await foreach (BlobHierarchyItem blob in container.GetBlobsByHierarchyAsync(BlobTraits.None, BlobStates.None, delimiter: "/", prefix: prefix, cancellationToken: cancellationToken))
        {
            TClient blobClient = GetClient(container, blob.Blob.Name);
            await blobClient.DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
    }

    public Task<bool> ExistsAsync(T entity, CancellationToken cancellationToken = default)
    {
        (string partitionKey, string rowKey) = GetEntityKeys(entity);
        return ExistsAsync(partitionKey, rowKey, cancellationToken);
    }

    public async Task<bool> ExistsAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blobClient = await GetClient(partitionKey, rowKey);
        return await blobClient.ExistsAsync(cancellationToken);
    }

    internal async Task<ETag> AddEntityWithETagAsync(T entity, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(entity);
        return await UploadWithConditionsAsync(blob, entity, new BlobRequestConditions { IfNoneMatch = ETag.All }, cancellationToken);
    }

    internal ETag AddEntityWithETag(T entity)
    {
        TClient blob = GetClientSync(entity);
        return UploadWithConditions(blob, entity, new BlobRequestConditions { IfNoneMatch = ETag.All });
    }

    internal async Task<ETag> UpdateEntityWithETagAsync(T entity, ETag ifMatch, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(entity);
        return await UploadWithConditionsAsync(blob, entity, new BlobRequestConditions { IfMatch = ifMatch }, cancellationToken);
    }

    internal ETag UpdateEntityWithETag(T entity, ETag ifMatch)
    {
        TClient blob = GetClientSync(entity);
        return UploadWithConditions(blob, entity, new BlobRequestConditions { IfMatch = ifMatch });
    }

    internal async Task DeleteEntityWithETagAsync(string partitionKey, string rowKey, ETag ifMatch, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);
        _ = await blob.DeleteAsync(conditions: new BlobRequestConditions { IfMatch = ifMatch }, cancellationToken: cancellationToken);
    }

    internal void DeleteEntityWithETag(string partitionKey, string rowKey, ETag ifMatch)
    {
        TClient blob = GetClientSync(partitionKey, rowKey);
        _ = blob.Delete(conditions: new BlobRequestConditions { IfMatch = ifMatch });
    }

    internal Task UploadCoreAsync(TClient blob, T entity, CancellationToken cancellationToken)
        => Upload(blob, entity, cancellationToken);

    internal Task<ETag> UploadWithConditionsCoreAsync(TClient blob, T entity, BlobRequestConditions conditions, CancellationToken cancellationToken)
        => UploadWithConditionsAsync(blob, entity, conditions, cancellationToken);

    internal ETag UploadWithConditionsCore(TClient blob, T entity, BlobRequestConditions conditions)
        => UploadWithConditions(blob, entity, conditions);

    protected virtual BinaryData SerializeEntity(T entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags)
    {
        metadata = null;
        tags = Options.UseTags ? CreateTags(entity) : null;
        return Options.Serializer.Serialize(Name, entity);
    }

    protected abstract Task Upload(TClient blob, T entity, CancellationToken cancellationToken);

    protected abstract Task<ETag> UploadWithConditionsAsync(TClient blob, T entity, BlobRequestConditions conditions, CancellationToken cancellationToken);

    protected abstract ETag UploadWithConditions(TClient blob, T entity, BlobRequestConditions conditions);

    protected Dictionary<string, string> CreateTags(T entity)
    {
        Dictionary<string, string> tags = new(2 + Tags.Count)
        {
            [PartitionTagConstant] = entity.PartitionKey,
            [RowTagConstant] = entity.RowKey
        };

        foreach (string tag in Tags)
        {
            object? tagValue = entity[tag];

            if (tagValue is not null)
            {
                tags[tag] = tagValue.ToString()!;
            }
        }

        return tags;
    }

    internal async Task<(T? Entity, ETag ETag)> GetEntityOrDefaultWithETagAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);
        return await DownloadWithETagAsync(blob, cancellationToken);
    }

    internal (T? Entity, ETag ETag) GetEntityOrDefaultWithETag(string partitionKey, string rowKey)
    {
        TClient blob = GetClientSync(partitionKey, rowKey);
        return DownloadWithETag(blob);
    }

    internal virtual async Task<(T? Entity, ETag ETag)> DownloadWithETagAsync(TClient blob, CancellationToken cancellationToken)
    {
        Response<BlobDownloadResult> response;
        try
        {
            response = await blob.DownloadContentAsync(cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (default, default);
        }

        BinaryData content = response.Value.Content;
        ETag etag = response.Value.Details.ETag;
        if (content.ToMemory().Length == 0)
        {
            return (default, etag);
        }

#if NET
        await using Stream stream = content.ToStream();
#else
        using Stream stream = content.ToStream();
#endif
        T? entity = await DeserializeContentAsync(blob, response.Value.Details.Metadata, stream, cancellationToken);
        return (entity, etag);
    }

    internal virtual (T? Entity, ETag ETag) DownloadWithETag(TClient blob)
    {
        Response<BlobDownloadResult> response;
        try
        {
            response = blob.DownloadContent();
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return (default, default);
        }

        BinaryData content = response.Value.Content;
        ETag etag = response.Value.Details.ETag;
        if (content.ToMemory().Length == 0)
        {
            return (default, etag);
        }

        T? entity = DeserializeContentSync(blob, response.Value.Details.Metadata, content);
        return (entity, etag);
    }

    protected virtual ValueTask<T?> DeserializeContentAsync(TClient blob, IDictionary<string, string>? metadata, Stream content, CancellationToken cancellationToken)
        => Options.Serializer.DeserializeAsync<T>(Name, content, cancellationToken);

    protected virtual T? DeserializeContentSync(TClient blob, IDictionary<string, string>? metadata, BinaryData content)
        => PolymorphicBlobHelpers.DeserializeSync<T>(Options.Serializer, Name, content);

    internal virtual async Task<T?> DownloadAsync(TClient blob, CancellationToken cancellationToken)
    {
#if NET
        await using Stream stream = await GetStreamAsync(blob, cancellationToken);
#else
        using Stream stream = await GetStreamAsync(blob, cancellationToken);
#endif

        if (stream.Length is 0)
        {
            return default;
        }

        return await Options.Serializer.DeserializeAsync<T>(Name, stream, cancellationToken);
    }

    private static async Task<Stream> GetStreamAsync(TClient blob, CancellationToken cancellationToken)
    {
        MemoryStream stream = new();
        await blob.DownloadToAsync(stream, cancellationToken);
        stream.Position = 0;
        return stream;
    }

    public async Task<(bool success, Stream? stream)> TryGetStreamAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        TClient blob = await GetClient(partitionKey, rowKey);

        if (!await blob.ExistsAsync(cancellationToken))
        {
            return (false, null);
        }

        Stream stream = await GetStreamAsync(blob, cancellationToken);
        return (true, stream);
    }

    public async Task<Stream> GetStreamAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default)
    {
        var (success, stream) = await TryGetStreamAsync(partitionKey, rowKey, cancellationToken);

        if (!success)
        {
            throw new KeyNotFoundException($"Entity with PartitionKey '{partitionKey}' and RowKey = '{rowKey}' was not found.");
        }

        return stream!;
    }

    public async IAsyncEnumerable<string> FindRowsAsync(string partition, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
#if NET
        ArgumentNullException.ThrowIfNull(partition);
#else
        if (partition is null)
        {
            throw new ArgumentNullException(nameof(partition));
        }
#endif

        BlobContainerClient container = await ContainerClient;

        if (Options.UseTags)
        {
            string filter = $"{PartitionTagConstant}='{partition}'";
            await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(filter, cancellationToken))
            {
                yield return BlobId.Parse(blob.BlobName).RowKey;
            }
        }
        else
        {
            await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: partition + '/', cancellationToken: cancellationToken))
            {
                yield return BlobId.Parse(blob.Name).RowKey;
            }
        }
    }

    public async IAsyncEnumerable<string> FindPartitionsAsync(string row, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
#if NET
        ArgumentNullException.ThrowIfNull(row);
#else
        if (row is null)
        {
            throw new ArgumentNullException(nameof(row));
        }
#endif

        BlobContainerClient container = await ContainerClient;

        if (Options.UseTags)
        {
            string filter = $"{RowTagConstant}='{row}'";
            await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(filter, cancellationToken))
            {
                yield return BlobId.Parse(blob.BlobName).PartitionKey;
            }
        }
        else
        {
            await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, cancellationToken: cancellationToken))
            {
                BlobId id = BlobId.Parse(blob.Name);
                if (id.RowKey == row)
                {
                    yield return id.PartitionKey;
                }
            }
        }
    }

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => QueryAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

    public IAsyncEnumerable<T> QueryAsync(CancellationToken cancellationToken = default) => QueryAsync(null!, cancellationToken);

    public async IAsyncEnumerable<T> QueryAsync(Expression<Func<T, bool>> filter, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach ((TClient _, LazyAsync<T?> lazyEntity) in QueryInternalAsync(filter, cancellationToken))
        {
            T? entity = await lazyEntity;
            if (entity is not null)
            {
                yield return entity;
            }
        }
    }

    internal IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> QueryInternalAsync(Expression<Func<T, bool>>? filter, CancellationToken cancellationToken = default)
    {
        if (filter is null)
        {
            return IterateAllBlobs(cancellationToken);
        }

        return Options.QueryHandlerFactory.QueryAsync(this, filter, cancellationToken);
    }

    internal virtual async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> IterateAllBlobs([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        BlobContainerClient container = await ContainerClient;

        await foreach (BlobItem blob in GetAllBlobItemsAsync(cancellationToken))
        {
            TClient client = GetClient(container, blob.Name);
            yield return (client, new(() => DownloadAsync(client, cancellationToken)));
        }
    }

    internal virtual async IAsyncEnumerable<BlobItem> GetAllBlobItemsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        BlobContainerClient container = await ContainerClient;
        await foreach (BlobItem blob in GetAllBlobItemsAsync(container, cancellationToken))
        {
            yield return blob;
        }
    }

    private static async IAsyncEnumerable<BlobItem> GetAllBlobItemsAsync(BlobContainerClient container, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.Tags, BlobStates.None, cancellationToken: cancellationToken))
        {
            yield return blob;
        }
    }

    internal async IAsyncEnumerable<(T Entity, ETag ETag)> QueryWithETagAsync(
        Expression<Func<T, bool>>? filter,
        int? limit,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (limit <= 0)
        {
            yield break;
        }

        int yielded = 0;
        IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> results = filter is null
            ? IterateAllBlobsWithETagAsync(prefix: null, cancellationToken)
            : Options.QueryHandlerFactory.QueryWithETagAsync(this, filter, cancellationToken);

        await foreach ((TClient _, LazyAsync<(T? Entity, ETag ETag)> lazyEntity) in results)
        {
            (T? entity, ETag etag) = await lazyEntity;
            if (entity is not null)
            {
                yield return (entity, etag);

                if (limit.HasValue && ++yielded >= limit.Value)
                {
                    yield break;
                }
            }
        }
    }

    internal IEnumerable<(T Entity, ETag ETag)> QueryWithETag(
        Expression<Func<T, bool>>? filter,
        int? limit)
    {
        if (limit <= 0)
        {
            yield break;
        }

        int yielded = 0;
        IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> results = filter is null
            ? IterateAllBlobsWithETag(prefix: null)
            : Options.QueryHandlerFactory.QueryWithETag(this, filter);

        foreach ((TClient _, Lazy<(T? Entity, ETag ETag)> lazyEntity) in results)
        {
            (T? entity, ETag etag) = lazyEntity.Value;
            if (entity is not null)
            {
                yield return (entity, etag);

                if (limit.HasValue && ++yielded >= limit.Value)
                {
                    yield break;
                }
            }
        }
    }

    internal virtual async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> IterateAllBlobsWithETagAsync(
        string? prefix,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        BlobContainerClient container = await ContainerClient;
        BlobTraits traits = Options.UseTags ? BlobTraits.Tags : BlobTraits.None;

        await foreach (BlobItem blob in container.GetBlobsAsync(traits, BlobStates.None, prefix: prefix, cancellationToken: cancellationToken))
        {
            TClient client = GetClient(container, blob.Name);
            yield return (client, new(() => DownloadWithETagAsync(client, cancellationToken)));
        }
    }

    internal virtual IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> IterateAllBlobsWithETag(string? prefix)
    {
        BlobContainerClient container = SyncContainerClient.Value;
        BlobTraits traits = Options.UseTags ? BlobTraits.Tags : BlobTraits.None;

        foreach (BlobItem blob in container.GetBlobs(traits, BlobStates.None, prefix: prefix))
        {
            TClient client = GetClient(container, blob.Name);
            yield return (client, new(() => DownloadWithETag(client)));
        }
    }

    internal virtual IEnumerable<BlobItem> GetAllBlobItemsSync(string? prefix = null)
    {
        BlobContainerClient container = SyncContainerClient.Value;
        BlobTraits traits = Options.UseTags ? BlobTraits.Tags : BlobTraits.None;

        foreach (BlobItem blob in container.GetBlobs(traits, BlobStates.None, prefix: prefix))
        {
            yield return blob;
        }
    }

    internal virtual async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> IterateBlobsByTagWithETagAsync(
        string filter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        BlobContainerClient container = await ContainerClient;

        await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(filter, cancellationToken))
        {
            TClient client = GetClient(container, blob.BlobName);
            yield return (client, new(() => DownloadWithETagAsync(client, cancellationToken)));
        }
    }

    internal virtual IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> IterateBlobsByTagWithETag(string filter)
    {
        if (!Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        BlobContainerClient container = SyncContainerClient.Value;

        foreach (TaggedBlobItem blob in container.FindBlobsByTags(filter))
        {
            TClient client = GetClient(container, blob.BlobName);
            yield return (client, new(() => DownloadWithETag(client)));
        }
    }

    internal virtual async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> IterateBlobsByTag(string filter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        BlobContainerClient container = await ContainerClient;

        await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(filter, cancellationToken))
        {
            TClient client = GetClient(container, blob.BlobName);
            yield return (client, new(() => DownloadAsync(client, cancellationToken)));
        }
    }
}