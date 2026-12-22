using Azure.Storage.Blobs.Specialized;
using System.Linq.Expressions;
using TableStorage.Visitors;

namespace TableStorage;

internal readonly struct BlobQueryHandler<T, TClient>(BaseBlobSet<T, TClient> blobset)
    where TClient : BlobBaseClient
    where T : IBlobEntity
{
    private readonly BaseBlobSet<T, TClient> _blobset = blobset;

    public IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> QueryAsync(Expression<Func<T, bool>>? filter, CancellationToken cancellationToken = default)
    {
        if (filter is null)
        {
            return _blobset.IterateAllBlobs(cancellationToken);
        }

        BlobQueryVisitor visitor = new(_blobset.ModelInfo, _blobset.Tags);
        Expression<Func<T, bool>> visitedFilter = visitor.VisitAndConvert(filter, nameof(QueryAsync));

        if (!visitor.Error)
        {
            if (_blobset.Options.UseTags)
            {
                if (visitor.SimpleFilter)
                {
                    return _blobset.IterateBlobsByTag(visitor.Filter!, cancellationToken);
                }
            }
        }

        throw new NotSupportedException("The filter is not supported");
    }

    public IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> QueryWithETagAsync(Expression<Func<T, bool>>? filter, CancellationToken cancellationToken = default)
    {
        if (filter is null)
        {
            return _blobset.IterateAllBlobsWithETagAsync(prefix: null, cancellationToken);
        }

        BlobQueryVisitor visitor = new(_blobset.ModelInfo, _blobset.Tags);
        _ = visitor.VisitAndConvert(filter, nameof(QueryWithETagAsync));

        if (!visitor.Error && _blobset.Options.UseTags && visitor.SimpleFilter && visitor.Filter is not null)
        {
            return _blobset.IterateBlobsByTagWithETagAsync(visitor.Filter, cancellationToken);
        }

        throw new NotSupportedException("The filter is not supported");
    }

    public IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> QueryWithETag(Expression<Func<T, bool>>? filter)
    {
        if (filter is null)
        {
            return _blobset.IterateAllBlobsWithETag(prefix: null);
        }

        BlobQueryVisitor visitor = new(_blobset.ModelInfo, _blobset.Tags);
        _ = visitor.VisitAndConvert(filter, nameof(QueryWithETag));

        if (!visitor.Error && _blobset.Options.UseTags && visitor.SimpleFilter && visitor.Filter is not null)
        {
            return _blobset.IterateBlobsByTagWithETag(visitor.Filter);
        }

        throw new NotSupportedException("The filter is not supported");
    }
}