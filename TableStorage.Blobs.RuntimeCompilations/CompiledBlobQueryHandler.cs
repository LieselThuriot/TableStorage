using Azure;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TableStorage.Visitors;

namespace TableStorage;

internal readonly struct CompiledBlobQueryHandler<T, TClient>(BaseBlobSet<T, TClient> blobset)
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

        if (!visitor.Error && visitor.Filter is not null) // Filter can be null e.g. when we have a silly query like x => True
        {
            if (_blobset.Options.UseTags)
            {
                if (visitor.SimpleFilter)
                {
                    return _blobset.IterateBlobsByTag(visitor.Filter, cancellationToken);
                }

                return IterateBlobsByTagAndComplexFilter(visitor.Filter, filter, cancellationToken);
            }
        }

        if (visitor.OperandError && _blobset.Options.UseTags)
        {
            return IterateFilteredByTagsAtRuntime(filter, visitor.TagOnlyFilter, cancellationToken);
        }

        return IterateFilteredAtRuntime(filter, cancellationToken);
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> IterateBlobsByTagAndComplexFilter(string filter, LazyFilteringExpression<T> compiledFilter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((TClient client, LazyAsync<T?> entity) result in _blobset.IterateBlobsByTag(filter, cancellationToken))
        {
            T? entity = await result.entity;
            if (entity is not null && compiledFilter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> IterateFilteredAtRuntime(LazyFilteringExpression<T> filter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((TClient client, LazyAsync<T?> entity) result in _blobset.IterateAllBlobs(cancellationToken))
        {
            T? entity = await result.entity;
            if (entity is not null && filter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<T?> entity)> IterateFilteredByTagsAtRuntime(Expression<Func<T, bool>> filter, bool tagOnlyFilter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_blobset.Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        LazyFilteringExpression<T> originalCompiledFilter = filter;

        BlobTagQueryVisitor<T> visitor = new(_blobset.ModelInfo, _blobset.Tags);
        var visitedFilter = (Expression<Func<BlobTagAccessor, bool>>)visitor.Visit(filter);
        LazyFilteringExpression<BlobTagAccessor> compiledFilter = visitedFilter;

        await foreach (BlobItem blob in _blobset.GetAllBlobItemsAsync(cancellationToken))
        {
            BlobTagAccessor tags = new(blob.Tags);

            if (!compiledFilter.Invoke(tags))
            {
                continue;
            }

            TClient client = await _blobset.GetClient(blob.Name);

            BaseBlobSet<T, TClient> set = _blobset;
            LazyAsync<T?> entity = new(() => set.DownloadAsync(client, cancellationToken));

            if (!tagOnlyFilter)
            {
                var entityResult = await entity;
                if (entityResult is null || !originalCompiledFilter.Invoke(entityResult))
                {
                    continue;
                }
            }

            yield return (client, entity);
        }
    }

    public IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> QueryWithETagAsync(Expression<Func<T, bool>>? filter, CancellationToken cancellationToken = default)
    {
        if (filter is null)
        {
            return _blobset.IterateAllBlobsWithETagAsync(prefix: null, cancellationToken);
        }

        BlobQueryVisitor visitor = new(_blobset.ModelInfo, _blobset.Tags);
        _ = visitor.VisitAndConvert(filter, nameof(QueryWithETagAsync));

        if (!visitor.Error && visitor.Filter is not null)
        {
            if (_blobset.Options.UseTags)
            {
                if (visitor.SimpleFilter)
                {
                    return _blobset.IterateBlobsByTagWithETagAsync(visitor.Filter, cancellationToken);
                }

                return IterateBlobsByTagAndComplexFilterWithETagAsync(visitor.Filter, filter, cancellationToken);
            }
        }

        if (visitor.OperandError && _blobset.Options.UseTags)
        {
            return IterateFilteredByTagsAtRuntimeWithETagAsync(filter, visitor.TagOnlyFilter, cancellationToken);
        }

        string? prefix = TryExtractPartitionKeyPrefix(_blobset.ModelInfo, filter);
        return IterateFilteredAtRuntimeWithETagAsync(filter, prefix, cancellationToken);
    }

    public IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> QueryWithETag(Expression<Func<T, bool>>? filter)
    {
        if (filter is null)
        {
            return _blobset.IterateAllBlobsWithETag(prefix: null);
        }

        BlobQueryVisitor visitor = new(_blobset.ModelInfo, _blobset.Tags);
        _ = visitor.VisitAndConvert(filter, nameof(QueryWithETag));

        if (!visitor.Error && visitor.Filter is not null)
        {
            if (_blobset.Options.UseTags)
            {
                if (visitor.SimpleFilter)
                {
                    return _blobset.IterateBlobsByTagWithETag(visitor.Filter);
                }

                return IterateBlobsByTagAndComplexFilterWithETag(visitor.Filter, filter);
            }
        }

        if (visitor.OperandError && _blobset.Options.UseTags)
        {
            return IterateFilteredByTagsAtRuntimeWithETag(filter, visitor.TagOnlyFilter);
        }

        string? prefix = TryExtractPartitionKeyPrefix(_blobset.ModelInfo, filter);
        return IterateFilteredAtRuntimeWithETag(filter, prefix);
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> IterateBlobsByTagAndComplexFilterWithETagAsync(
        string filter,
        LazyFilteringExpression<T> compiledFilter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((TClient client, LazyAsync<(T? Entity, ETag ETag)> entity) result in _blobset.IterateBlobsByTagWithETagAsync(filter, cancellationToken))
        {
            (T? entity, ETag _) = await result.entity;
            if (entity is not null && compiledFilter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> IterateBlobsByTagAndComplexFilterWithETag(
        string filter,
        LazyFilteringExpression<T> compiledFilter)
    {
        foreach ((TClient client, Lazy<(T? Entity, ETag ETag)> entity) result in _blobset.IterateBlobsByTagWithETag(filter))
        {
            (T? entity, ETag _) = result.entity.Value;
            if (entity is not null && compiledFilter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> IterateFilteredAtRuntimeWithETagAsync(
        LazyFilteringExpression<T> filter,
        string? prefix,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach ((TClient client, LazyAsync<(T? Entity, ETag ETag)> entity) result in _blobset.IterateAllBlobsWithETagAsync(prefix, cancellationToken))
        {
            (T? entity, ETag _) = await result.entity;
            if (entity is not null && filter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> IterateFilteredAtRuntimeWithETag(
        LazyFilteringExpression<T> filter,
        string? prefix)
    {
        foreach ((TClient client, Lazy<(T? Entity, ETag ETag)> entity) result in _blobset.IterateAllBlobsWithETag(prefix))
        {
            (T? entity, ETag _) = result.entity.Value;
            if (entity is not null && filter.Invoke(entity))
            {
                yield return result;
            }
        }
    }

    private async IAsyncEnumerable<(TClient client, LazyAsync<(T? Entity, ETag ETag)> entity)> IterateFilteredByTagsAtRuntimeWithETagAsync(
        Expression<Func<T, bool>> filter,
        bool tagOnlyFilter,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!_blobset.Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        LazyFilteringExpression<T> originalCompiledFilter = filter;

        BlobTagQueryVisitor<T> visitor = new(_blobset.ModelInfo, _blobset.Tags);
        var visitedFilter = (Expression<Func<BlobTagAccessor, bool>>)visitor.Visit(filter);
        LazyFilteringExpression<BlobTagAccessor> compiledFilter = visitedFilter;

        await foreach (BlobItem blob in _blobset.GetAllBlobItemsAsync(cancellationToken))
        {
            BlobTagAccessor tags = new(blob.Tags);

            if (!compiledFilter.Invoke(tags))
            {
                continue;
            }

            TClient client = await _blobset.GetClient(blob.Name);

            BaseBlobSet<T, TClient> set = _blobset;
            LazyAsync<(T? Entity, ETag ETag)> entity = new(() => set.DownloadWithETagAsync(client, cancellationToken));

            if (!tagOnlyFilter)
            {
                (T? entityResult, ETag _) = await entity;
                if (entityResult is null || !originalCompiledFilter.Invoke(entityResult))
                {
                    continue;
                }
            }

            yield return (client, entity);
        }
    }

    private IEnumerable<(TClient client, Lazy<(T? Entity, ETag ETag)> entity)> IterateFilteredByTagsAtRuntimeWithETag(
        Expression<Func<T, bool>> filter,
        bool tagOnlyFilter)
    {
        if (!_blobset.Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        LazyFilteringExpression<T> originalCompiledFilter = filter;

        BlobTagQueryVisitor<T> visitor = new(_blobset.ModelInfo, _blobset.Tags);
        var visitedFilter = (Expression<Func<BlobTagAccessor, bool>>)visitor.Visit(filter);
        LazyFilteringExpression<BlobTagAccessor> compiledFilter = visitedFilter;

        foreach (BlobItem blob in _blobset.GetAllBlobItemsSync())
        {
            BlobTagAccessor tags = new(blob.Tags);

            if (!compiledFilter.Invoke(tags))
            {
                continue;
            }

            TClient client = _blobset.GetClientSync(blob.Name);

            BaseBlobSet<T, TClient> set = _blobset;
            Lazy<(T? Entity, ETag ETag)> entity = new(() => set.DownloadWithETag(client));

            if (!tagOnlyFilter)
            {
                (T? entityResult, ETag _) = entity.Value;
                if (entityResult is null || !originalCompiledFilter.Invoke(entityResult))
                {
                    continue;
                }
            }

            yield return (client, entity);
        }
    }

    private static string? TryExtractPartitionKeyPrefix(ModelInfo modelInfo, Expression<Func<T, bool>> filter)
        => TryExtractPartitionKeyFromExpression(filter.Body, filter.Parameters[0], modelInfo.PartitionKey, out string? pk)
            ? pk + "/"
            : null;

    private static bool TryExtractPartitionKeyFromExpression(
        Expression expression,
        ParameterExpression parameter,
        string partitionKeyPropertyName,
        out string? partitionKey)
    {
        if (expression is BinaryExpression { NodeType: ExpressionType.AndAlso } andExpr)
        {
            return TryExtractPartitionKeyFromExpression(andExpr.Left, parameter, partitionKeyPropertyName, out partitionKey)
                || TryExtractPartitionKeyFromExpression(andExpr.Right, parameter, partitionKeyPropertyName, out partitionKey);
        }

        if (expression is BinaryExpression { NodeType: ExpressionType.Equal } eq)
        {
            if (IsPartitionKeyMember(eq.Left, parameter, partitionKeyPropertyName)
                && ExpressionEvaluator.TryGetValue(UnwrapConvert(eq.Right), out object? rightValue)
                && rightValue is string rightString)
            {
                partitionKey = rightString;
                return true;
            }

            if (IsPartitionKeyMember(eq.Right, parameter, partitionKeyPropertyName)
                && ExpressionEvaluator.TryGetValue(UnwrapConvert(eq.Left), out object? leftValue)
                && leftValue is string leftString)
            {
                partitionKey = leftString;
                return true;
            }
        }

        partitionKey = null;
        return false;
    }

    private static bool IsPartitionKeyMember(Expression expression, ParameterExpression parameter, string partitionKeyPropertyName)
    {
        Expression unwrapped = UnwrapConvert(expression);
        if (unwrapped is MemberExpression member && UnwrapConvert(member.Expression!) == parameter)
        {
            string name = member.Member.Name;
            return string.Equals(name, partitionKeyPropertyName, StringComparison.Ordinal)
                || string.Equals(name, nameof(IBlobEntity.PartitionKey), StringComparison.Ordinal);
        }

        return false;
    }

    private static Expression UnwrapConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }
}