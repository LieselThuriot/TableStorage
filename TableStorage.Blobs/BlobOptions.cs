using Azure.Storage.Blobs.Specialized;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace TableStorage;

public sealed class BlobOptions
{
    internal BlobOptions()
    {
        QueryHandlerFactory = new QueryHandlerFactory();
    }

    public CreateIfNotExistsMode CreateContainerIfNotExists { get; set; } = CreateIfNotExistsMode.Once;

    public IBlobSerializer Serializer { get; set; } = default!;

    public bool UseTags { get; set; } = true;

    internal IQueryHandlerFactory QueryHandlerFactory { get; set; }
}

internal interface IQueryHandlerFactory
{
    public IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> QueryAsync<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>> filter, CancellationToken cancellationToken)
        where T : IBlobEntity
        where TClient : BlobBaseClient;

    public IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> QueryWithETagAsync<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>>? filter, CancellationToken cancellationToken)
        where T : IBlobEntity
        where TClient : BlobBaseClient;

    public IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> QueryWithETag<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>>? filter)
        where T : IBlobEntity
        where TClient : BlobBaseClient;
}

internal sealed class QueryHandlerFactory : IQueryHandlerFactory
{
    public async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> QueryAsync<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>> filter, [EnumeratorCancellation] CancellationToken cancellationToken)
        where T : IBlobEntity
        where TClient : BlobBaseClient
    {
        BlobQueryHandler<T, TClient> handler = new(baseBlobSet);

        await foreach ((TClient client, LazyAsync<T?> entity) result in handler.QueryAsync(filter, cancellationToken))
        {
            yield return result;
        }
    }

    public async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> QueryWithETagAsync<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>>? filter, [EnumeratorCancellation] CancellationToken cancellationToken)
        where T : IBlobEntity
        where TClient : BlobBaseClient
    {
        BlobQueryHandler<T, TClient> handler = new(baseBlobSet);

        await foreach ((TClient client, LazyAsync<(T? Entity, ETag ETag)> entity) result in handler.QueryWithETagAsync(filter, cancellationToken))
        {
            yield return result;
        }
    }

    public IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> QueryWithETag<T, TClient>(BaseBlobSet<T, TClient> baseBlobSet, Expression<Func<T, bool>>? filter)
        where T : IBlobEntity
        where TClient : BlobBaseClient
    {
        BlobQueryHandler<T, TClient> handler = new(baseBlobSet);
        return handler.QueryWithETag(filter);
    }
}