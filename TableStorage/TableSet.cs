using System.Linq.Expressions;
using TableStorage.Linq;
using TableStorage.Visitors;

namespace TableStorage;

public abstract class TableSet<T> : IStorageSet<T>
    where T : class, ITableEntity
{
    public string Name { get; }
    public Type Type => ModelInfo.EntityType;
    public string EntityType => ModelInfo.EntityType.Name;

    internal LazyAsync<TableClient> LazyClient { get; }
    internal Lazy<TableClient> LazySyncClient { get; }
    internal TableOptions Options { get; }
    internal Func<Type, ModelInfo> InfoProvider { get; }

    public ModelInfo ModelInfo { get; }
    public ModelInfo GetModelInfo<TType>() => GetModelInfo(typeof(TType));
    public ModelInfo GetModelInfo(Type type) => InfoProvider(type);

    internal TableSet(TableStorageFactory factory, string tableName, TableOptions options, Func<Type, ModelInfo> infoProvider)
        : this(new(() => factory.GetClient(tableName)), new(() => factory.GetClientSync(tableName)), tableName, options, infoProvider)
    {
    }

    internal TableSet(LazyAsync<TableClient> lazyClient, Lazy<TableClient> lazySyncClient, string tableName, TableOptions options, Func<Type, ModelInfo> infoProvider)
    {
        InfoProvider = infoProvider;
        ModelInfo = infoProvider(typeof(T));
        Name = tableName;
        LazyClient = lazyClient;
        LazySyncClient = lazySyncClient;
        Options = options;
    }

    public virtual IFilteredTableQueryable<TDerived> OfType<TDerived>()
        where TDerived : class, T
    {
        if (this is TableSet<TDerived> sameSet)
        {
            return TableSetQueryHelper.From(sameSet);
        }

        throw new NotSupportedException($"OfType<{typeof(TDerived).Name}>() is only supported on polymorphic TableSet<{typeof(T).Name}> instances.");
    }

    public abstract Task AddEntityAsync(T entity, CancellationToken cancellationToken = default);

    public Task DeleteEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => DeleteEntityAsync(partitionKey, rowKey, ETag.All, cancellationToken);

    public async Task DeleteEntityAsync(string partitionKey, string rowKey, ETag ifMatch, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.DeleteEntityAsync(partitionKey, rowKey, ifMatch, cancellationToken);
    }

    public virtual async Task DeleteEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.DeleteEntityAsync(entity.PartitionKey, entity.RowKey, entity.ETag, cancellationToken);
    }

    public Task SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions, CancellationToken cancellationToken = default)
    {
        return SubmitTransactionAsync(transactionActions, Options.TransactionSafety, cancellationToken);
    }

    public virtual Task SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
    {
        return transactionSafety switch
        {
            TransactionSafety.Enabled => SafelySubmit(),
            TransactionSafety.Disabled => UnsafelySubmit(),
            _ => throw new NotSupportedException(),
        };

        async Task SafelySubmit()
        {
            TableClient client = await LazyClient;
            foreach (IGrouping<string, TableTransactionAction>? partition in transactionActions.GroupBy(x => x.Entity.PartitionKey))
            {
                foreach (IEnumerable<TableTransactionAction> chunk in partition.Chunk(Options.TransactionChunkSize))
                {
                    await client.SubmitTransactionAsync(chunk, cancellationToken);
                }
            }
        }

        async Task UnsafelySubmit()
        {
            TableClient client = await LazyClient;
            await client.SubmitTransactionAsync(transactionActions, cancellationToken);
        }
    }

    internal virtual Task<List<(TableTransactionAction Action, Response Response)>> SubmitTransactionWithResponsesAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
    {
        return transactionSafety switch
        {
            TransactionSafety.Enabled => SafelySubmit(),
            TransactionSafety.Disabled => UnsafelySubmit(),
            _ => throw new NotSupportedException(),
        };

        async Task<List<(TableTransactionAction Action, Response Response)>> SafelySubmit()
        {
            TableClient client = await LazyClient;
            List<(TableTransactionAction Action, Response Response)> results = [];

            foreach (IGrouping<string, TableTransactionAction>? partition in transactionActions.GroupBy(x => x.Entity.PartitionKey))
            {
                foreach (IEnumerable<TableTransactionAction> chunk in partition.Chunk(Options.TransactionChunkSize))
                {
                    TableTransactionAction[] chunkActions = chunk as TableTransactionAction[] ?? [.. chunk];
                    if (chunkActions.Length == 0)
                    {
                        continue;
                    }

                    Response<IReadOnlyList<Response>> response = await client.SubmitTransactionAsync(chunkActions, cancellationToken);
                    IReadOnlyList<Response> responses = response.Value;

                    for (int i = 0; i < chunkActions.Length; i++)
                    {
                        results.Add((chunkActions[i], responses[i]));
                    }
                }
            }

            return results;
        }

        async Task<List<(TableTransactionAction Action, Response Response)>> UnsafelySubmit()
        {
            TableClient client = await LazyClient;
            TableTransactionAction[] actions = transactionActions as TableTransactionAction[] ?? [.. transactionActions];

            if (actions.Length == 0)
            {
                return [];
            }

            List<(TableTransactionAction Action, Response Response)> results = [];
            Response<IReadOnlyList<Response>> response = await client.SubmitTransactionAsync(actions, cancellationToken);
            IReadOnlyList<Response> responses = response.Value;

            for (int i = 0; i < actions.Length; i++)
            {
                results.Add((actions[i], responses[i]));
            }

            return results;
        }
    }

    internal virtual List<(TableTransactionAction Action, Response Response)> SubmitTransactionWithResponses(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety)
    {
        return transactionSafety switch
        {
            TransactionSafety.Enabled => SafelySubmit(),
            TransactionSafety.Disabled => UnsafelySubmit(),
            _ => throw new NotSupportedException(),
        };

        List<(TableTransactionAction Action, Response Response)> SafelySubmit()
        {
            TableClient client = LazySyncClient.Value;
            List<(TableTransactionAction Action, Response Response)> results = [];

            foreach (IGrouping<string, TableTransactionAction>? partition in transactionActions.GroupBy(x => x.Entity.PartitionKey))
            {
                foreach (IEnumerable<TableTransactionAction> chunk in partition.Chunk(Options.TransactionChunkSize))
                {
                    TableTransactionAction[] chunkActions = chunk as TableTransactionAction[] ?? [.. chunk];
                    if (chunkActions.Length == 0)
                    {
                        continue;
                    }

                    Response<IReadOnlyList<Response>> response = client.SubmitTransaction(chunkActions);
                    IReadOnlyList<Response> responses = response.Value;

                    for (int i = 0; i < chunkActions.Length; i++)
                    {
                        results.Add((chunkActions[i], responses[i]));
                    }
                }
            }

            return results;
        }

        List<(TableTransactionAction Action, Response Response)> UnsafelySubmit()
        {
            TableClient client = LazySyncClient.Value;
            TableTransactionAction[] actions = transactionActions as TableTransactionAction[] ?? [.. transactionActions];

            if (actions.Length == 0)
            {
                return [];
            }

            List<(TableTransactionAction Action, Response Response)> results = [];
            Response<IReadOnlyList<Response>> response = client.SubmitTransaction(actions);
            IReadOnlyList<Response> responses = response.Value;

            for (int i = 0; i < actions.Length; i++)
            {
                results.Add((actions[i], responses[i]));
            }

            return results;
        }
    }

    public Task UpdateEntityAsync(T entity, CancellationToken cancellationToken = default) => UpdateEntityAsync(entity, entity.ETag, null, cancellationToken);

    public abstract Task UpdateEntityAsync(T entity, ETag ifMatch, TableUpdateMode? mode, CancellationToken cancellationToken = default);

    public Task UpsertEntityAsync(T entity, CancellationToken cancellationToken = default) => UpsertEntityAsync(entity, null, cancellationToken);

    public abstract Task UpsertEntityAsync(T entity, TableUpdateMode? mode, CancellationToken cancellationToken = default);

    public Task<T?> GetEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => GetEntityAsync(partitionKey, rowKey, null, cancellationToken);

    public abstract Task<T?> GetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default);

    public Task<T?> GetEntityOrDefaultAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => GetEntityOrDefaultAsync(partitionKey, rowKey, null, cancellationToken);

    public async Task<T?> GetEntityOrDefaultAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        (bool _, T? entity) = await TryGetEntityAsync(partitionKey, rowKey, select, cancellationToken);
        return entity;
    }

    public Task<(bool success, T? entity)> TryGetEntityAsync(string partitionKey, string rowKey, CancellationToken cancellationToken = default) => TryGetEntityAsync(partitionKey, rowKey, null, cancellationToken);

    public abstract Task<(bool success, T? entity)> TryGetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default);

    public IAsyncEnumerable<T> QueryAsync(CancellationToken cancellationToken = default) => QueryAsync((string?)null, null, null, cancellationToken);

    public IAsyncEnumerable<T> QueryAsync(string? filter, CancellationToken cancellationToken = default) => QueryAsync(filter, null, null, cancellationToken);

    public abstract IAsyncEnumerable<T> QueryAsync(string? filter, int? maxPerPage, IEnumerable<string>? select, CancellationToken cancellationToken = default);

    public IAsyncEnumerable<T> QueryAsync(Expression<Func<T, bool>> filter, CancellationToken cancellationToken = default) => QueryAsync(filter, null, null, cancellationToken);

    public virtual IAsyncEnumerable<T> QueryAsync(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        if (ModelInfo.HasProxies())
        {
            WhereVisitor visitor = new(ModelInfo);
            filter = (Expression<Func<T, bool>>)visitor.Visit(filter);
        }

        return InternalQueryAsync(filter, maxPerPage, select, cancellationToken);
    }

    internal abstract IAsyncEnumerable<T> InternalQueryAsync(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select, CancellationToken cancellationToken = default);

    internal async Task<TableClient> GetClientAsync() => await LazyClient;

    internal TableClient GetClientSync() => LazySyncClient.Value;

    internal abstract T? GetEntityOrDefault(string partitionKey, string rowKey, IEnumerable<string>? select);

    internal abstract IEnumerable<T> Query(string? filter, int? maxPerPage, IEnumerable<string>? select);

    internal virtual IEnumerable<T> Query(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select)
    {
        if (ModelInfo.HasProxies())
        {
            WhereVisitor visitor = new(ModelInfo);
            filter = (Expression<Func<T, bool>>)visitor.Visit(filter);
        }

        return InternalQuery(filter, maxPerPage, select);
    }

    internal abstract IEnumerable<T> InternalQuery(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select);

    public IAsyncEnumerator<T> GetAsyncEnumerator(CancellationToken cancellationToken = default) => QueryAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);

    #region Bulk Operations

    protected abstract Task ExecuteInBulkAsync(IEnumerable<T> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken);

    public Task BulkInsertAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
    {
        return ExecuteInBulkAsync(entities, TableTransactionActionType.Add, cancellationToken);
    }

    protected virtual BulkOperation GetBulkOperation(BulkOperation? bulkOperation)
    {
        if (bulkOperation.HasValue)
        {
            return bulkOperation.GetValueOrDefault();
        }

        return Options.BulkOperation;
    }

    public Task BulkUpdateAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) => BulkUpdateAsync(entities, null, cancellationToken);

    public Task BulkUpdateAsync(IEnumerable<T> entities, BulkOperation? bulkOperation, CancellationToken cancellationToken = default)
    {
        TableTransactionActionType tableTransactionActionType = GetBulkOperation(bulkOperation) switch
        {
            BulkOperation.Replace => TableTransactionActionType.UpdateReplace,
            BulkOperation.Merge => TableTransactionActionType.UpdateMerge,
            _ => throw new NotSupportedException(),
        };

        return ExecuteInBulkAsync(entities, tableTransactionActionType, cancellationToken);
    }

    public Task BulkUpsertAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default) => BulkUpsertAsync(entities, null, cancellationToken);

    public Task BulkUpsertAsync(IEnumerable<T> entities, BulkOperation? bulkOperation, CancellationToken cancellationToken = default)
    {
        TableTransactionActionType tableTransactionActionType = GetBulkOperation(bulkOperation) switch
        {
            BulkOperation.Replace => TableTransactionActionType.UpsertReplace,
            BulkOperation.Merge => TableTransactionActionType.UpsertMerge,
            _ => throw new NotSupportedException(),
        };

        return ExecuteInBulkAsync(entities, tableTransactionActionType, cancellationToken);
    }

    public Task BulkDeleteAsync(IEnumerable<T> entities, CancellationToken cancellationToken = default)
    {
        return ExecuteInBulkAsync(entities, TableTransactionActionType.Delete, cancellationToken);
    }
    #endregion Bulk Operations

    #region Merge Operations

    internal virtual void StampPolymorphicDiscriminator(TableEntity entity, Type entityType, bool isUpsert)
    {
    }

    internal async Task UpdateAsync(ITableEntity entity, CancellationToken cancellationToken)
    {
        TableClient client = await LazyClient;
        await client.UpdateEntityAsync(entity, entity.ETag, TableUpdateMode.Merge, cancellationToken);
    }

    internal async Task UpsertAsync(ITableEntity entity, CancellationToken cancellationToken)
    {
        TableClient client = await LazyClient;
        await client.UpsertEntityAsync(entity, TableUpdateMode.Merge, cancellationToken);
    }
    #endregion Merge Operations
}