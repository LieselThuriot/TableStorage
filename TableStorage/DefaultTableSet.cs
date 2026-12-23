using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TableStorage.Visitors;

namespace TableStorage;

internal class DefaultTableSet<T> : TableSet<T>
    where T : class, ITableEntity, new()
{
    internal DefaultTableSet(TableStorageFactory factory, string tableName, TableOptions options, Func<Type, ModelInfo> infoProvider)
        : base(factory, tableName, options, infoProvider)
    {
    }

    public override async Task AddEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.AddEntityAsync(entity, cancellationToken);
    }

    public override async Task UpdateEntityAsync(T entity, ETag ifMatch, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.UpdateEntityAsync(entity, ifMatch, mode ?? Options.TableMode, cancellationToken);
    }

    public override async Task UpsertEntityAsync(T entity, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.UpsertEntityAsync(entity, mode ?? Options.TableMode, cancellationToken);
    }

    public override async Task<T?> GetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        Response<T> result = await client.GetEntityAsync<T>(partitionKey, rowKey, select, cancellationToken);
        return result.Value;
    }

    public override async Task<(bool success, T? entity)> TryGetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        NullableResponse<T> result = await client.GetEntityIfExistsAsync<T>(partitionKey, rowKey, select, cancellationToken);

        if (result.HasValue)
        {
            T entity = result.Value!;
            return (true, entity);
        }

        return (false, default);
    }

    public override async IAsyncEnumerable<T> QueryAsync(string? filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await foreach (T entity in client.QueryAsync<T>(filter, maxPerPage ?? Options.PageSize, select, cancellationToken))
        {
            yield return entity;
        }
    }

    internal override async IAsyncEnumerable<T> InternalQueryAsync(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        maxPerPage ??= Options.PageSize;

        if (Options.OptimizeQueries)
        {
            List<Expression<Func<T, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<T, bool>> splitFilter in splitFilters)
                {
                    await foreach (T entity in client.QueryAsync(splitFilter, maxPerPage, select, cancellationToken))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        await foreach (T entity in client.QueryAsync(filter, maxPerPage, select, cancellationToken))
        {
            yield return entity;
        }
    }

    internal override T? GetEntityOrDefault(string partitionKey, string rowKey, IEnumerable<string>? select)
    {
        TableClient client = LazySyncClient.Value;
        NullableResponse<T> result = client.GetEntityIfExists<T>(partitionKey, rowKey, select);
        return result.HasValue ? result.Value : default;
    }

    internal override IEnumerable<T> Query(string? filter, int? maxPerPage, IEnumerable<string>? select)
    {
        TableClient client = LazySyncClient.Value;
        foreach (T entity in client.Query<T>(filter, maxPerPage ?? Options.PageSize, select))
        {
            yield return entity;
        }
    }

    internal override IEnumerable<T> InternalQuery(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select)
    {
        TableClient client = LazySyncClient.Value;
        maxPerPage ??= Options.PageSize;

        if (Options.OptimizeQueries)
        {
            List<Expression<Func<T, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<T, bool>> splitFilter in splitFilters)
                {
                    foreach (T entity in client.Query(splitFilter, maxPerPage, select))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        foreach (T entity in client.Query(filter, maxPerPage, select))
        {
            yield return entity;
        }
    }

    protected override Task ExecuteInBulkAsync(IEnumerable<T> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken)
    {
        return SubmitTransactionAsync(entities.Select(x => new TableTransactionAction(tableTransactionActionType, x, x.ETag)), TransactionSafety.Enabled, cancellationToken);
    }
}
