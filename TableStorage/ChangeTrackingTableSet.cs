using System.Linq.Expressions;
using System.Runtime.CompilerServices;

namespace TableStorage;

internal sealed class ChangeTrackingTableSet<T> : DefaultTableSet<T>
    where T : class, ITableEntity, IChangeTracking, new()
{
    private ITableEntity GetEntity(T entity)
    {
        if (Options.ChangesOnly)
        {
            return entity.GetEntity();
        }

        return entity;
    }

    private TableUpdateMode GetUpdateMode(TableUpdateMode? mode)
    {
        if (mode.HasValue)
        {
            return mode.GetValueOrDefault();
        }

        TableOptions options = Options;

        if (options.ChangesOnly)
        {
            // If we're only tracking changes, we should default to Merge to avoid unchanged properties being overwritten with default values.
            return TableUpdateMode.Merge;
        }

        return options.TableMode;
    }

    protected override BulkOperation GetBulkOperation(BulkOperation? bulkOperation)
    {
        if (bulkOperation.HasValue)
        {
            return bulkOperation.GetValueOrDefault();
        }

        TableOptions options = Options;

        if (options.ChangesOnly)
        {
            // If we're only tracking changes, we should default to Merge to avoid unchanged properties being overwritten with default values.
            return BulkOperation.Merge;
        }

        return options.BulkOperation;
    }

    internal ChangeTrackingTableSet(TableStorageFactory factory, string tableName, TableOptions options, Func<Type, ModelInfo> infoProvider)
        : base(factory, tableName, options, infoProvider)
    {
    }

    public override async Task AddEntityAsync(T entity, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.AddEntityAsync(GetEntity(entity), cancellationToken);
    }

    public override async Task SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
    {
        await base.SubmitTransactionAsync(transactionActions, transactionSafety, cancellationToken);
        foreach (IChangeTracking entity in transactionActions.Select(x => x.Entity).OfType<IChangeTracking>())
        {
            entity.AcceptChanges();
        }
    }

    internal override async Task<List<(TableTransactionAction Action, Response Response)>> SubmitTransactionWithResponsesAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
    {
        List<(TableTransactionAction Action, Response Response)> results = await base.SubmitTransactionWithResponsesAsync(transactionActions, transactionSafety, cancellationToken);
        foreach (IChangeTracking entity in results.Select(x => x.Action.Entity).OfType<IChangeTracking>())
        {
            entity.AcceptChanges();
        }

        return results;
    }

    internal override List<(TableTransactionAction Action, Response Response)> SubmitTransactionWithResponses(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety)
    {
        List<(TableTransactionAction Action, Response Response)> results = base.SubmitTransactionWithResponses(transactionActions, transactionSafety);
        foreach (IChangeTracking entity in results.Select(x => x.Action.Entity).OfType<IChangeTracking>())
        {
            entity.AcceptChanges();
        }

        return results;
    }

    public async override Task UpdateEntityAsync(T entity, ETag ifMatch, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.UpdateEntityAsync(GetEntity(entity), ifMatch, GetUpdateMode(mode), cancellationToken);
    }

    public async override Task UpsertEntityAsync(T entity, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        await client.UpsertEntityAsync(GetEntity(entity), GetUpdateMode(mode), cancellationToken);
    }

    public override async Task<T?> GetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        T? entity = await base.GetEntityAsync(partitionKey, rowKey, select, cancellationToken);
        entity?.AcceptChanges();
        return entity;
    }

    public async override Task<(bool success, T? entity)> TryGetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        (bool success, T? entity) result = await base.TryGetEntityAsync(partitionKey, rowKey, select, cancellationToken);

        if (result.success)
        {
            result.entity!.AcceptChanges();
        }

        return result;
    }

    public async override IAsyncEnumerable<T> QueryAsync(string? filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (T entity in base.QueryAsync(filter, maxPerPage, select, cancellationToken))
        {
            entity.AcceptChanges();
            yield return entity;
        }
    }

    internal async override IAsyncEnumerable<T> InternalQueryAsync(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await foreach (T entity in base.InternalQueryAsync(filter, maxPerPage, select, cancellationToken))
        {
            entity.AcceptChanges();
            yield return entity;
        }
    }

    internal override T? GetEntityOrDefault(string partitionKey, string rowKey, IEnumerable<string>? select)
    {
        T? entity = base.GetEntityOrDefault(partitionKey, rowKey, select);
        entity?.AcceptChanges();
        return entity;
    }

    internal override IEnumerable<T> Query(string? filter, int? maxPerPage, IEnumerable<string>? select)
    {
        foreach (T entity in base.Query(filter, maxPerPage, select))
        {
            entity.AcceptChanges();
            yield return entity;
        }
    }

    internal override IEnumerable<T> InternalQuery(Expression<Func<T, bool>> filter, int? maxPerPage, IEnumerable<string>? select)
    {
        foreach (T entity in base.InternalQuery(filter, maxPerPage, select))
        {
            entity.AcceptChanges();
            yield return entity;
        }
    }

    protected override Task ExecuteInBulkAsync(IEnumerable<T> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken)
    {
        return SubmitTransactionAsync(entities.Select(GetEntity).Select(x => new TableTransactionAction(tableTransactionActionType, x, x.ETag)), TransactionSafety.Enabled, cancellationToken);
    }
}