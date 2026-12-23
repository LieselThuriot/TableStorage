using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TableStorage.Linq;
using TableStorage.Visitors;

namespace TableStorage;

internal sealed class PolymorphicTableSet<TBase> : TableSet<TBase>
    where TBase : class, ITableEntity
{
    internal IPolymorphicEntityMapper<TBase> Mapper { get; }

    internal PolymorphicTableSet(
        TableStorageFactory factory,
        string tableName,
        TableOptions options,
        Func<Type, ModelInfo> infoProvider,
        IPolymorphicEntityMapper<TBase> mapper)
        : base(factory, tableName, options, infoProvider)
    {
        Mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
    }

    public override IFilteredTableQueryable<TDerived> OfType<TDerived>()
    {
        return TableSetQueryHelper.From(new PolymorphicDerivedTableSet<TBase, TDerived>(this));
    }

    private TableUpdateMode GetUpdateMode(TBase entity, TableUpdateMode? mode)
    {
        if (mode.HasValue)
        {
            return mode.GetValueOrDefault();
        }

        if (entity is IChangeTracking && Options.ChangesOnly)
        {
            // If we're only tracking changes, we should default to Merge to avoid unchanged properties being overwritten with default values.
            return TableUpdateMode.Merge;
        }

        return Options.TableMode;
    }

    internal BulkOperation GetBulkOperationInternal(BulkOperation? bulkOperation) => GetBulkOperation(bulkOperation);

    protected override BulkOperation GetBulkOperation(BulkOperation? bulkOperation)
    {
        if (bulkOperation.HasValue)
        {
            return bulkOperation.GetValueOrDefault();
        }

        if (Options.ChangesOnly)
        {
            return BulkOperation.Merge;
        }

        return Options.BulkOperation;
    }

    public override async Task AddEntityAsync(TBase entity, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        ITableEntity tableEntity = Mapper.ToTableEntity(entity, changesOnly: false);
        await client.AddEntityAsync(tableEntity, cancellationToken);

        if (entity is IChangeTracking changeTracking)
        {
            changeTracking.AcceptChanges();
        }
    }

    public override async Task DeleteEntityAsync(TBase entity, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        ITableEntity tableEntity = Mapper.ToTableEntity(entity, changesOnly: false);
        await client.DeleteEntityAsync(tableEntity.PartitionKey, tableEntity.RowKey, entity.ETag, cancellationToken);
    }

    internal override void StampPolymorphicDiscriminator(TableEntity entity, Type entityType, bool isUpsert)
    {
        if (!Mapper.TryGetDiscriminatorValue(entityType, out string? discVal) || discVal is null)
        {
            throw new InvalidOperationException($"Type '{entityType.FullName}' is not a registered polymorphic derived type of '{typeof(TBase).Name}'.");
        }

        switch (Mapper.DiscriminatorMode)
        {
            case TableDiscriminatorMode.PartitionKey:
                entity.PartitionKey = discVal;
                break;
            case TableDiscriminatorMode.RowKey:
                entity.RowKey = discVal;
                break;
            default:
                if (isUpsert || !entity.ContainsKey(Mapper.DiscriminatorColumn))
                {
                    entity[Mapper.DiscriminatorColumn] = discVal;
                }

                break;
        }
    }

    public override async Task UpdateEntityAsync(TBase entity, ETag ifMatch, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        bool changesOnly = entity is IChangeTracking && Options.ChangesOnly;
        ITableEntity tableEntity = Mapper.ToTableEntity(entity, changesOnly);
        await client.UpdateEntityAsync(tableEntity, ifMatch, GetUpdateMode(entity, mode), cancellationToken);

        if (entity is IChangeTracking changeTracking)
        {
            changeTracking.AcceptChanges();
        }
    }

    public override async Task UpsertEntityAsync(TBase entity, TableUpdateMode? mode, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        bool changesOnly = entity is IChangeTracking && Options.ChangesOnly;
        ITableEntity tableEntity = Mapper.ToTableEntity(entity, changesOnly);
        await client.UpsertEntityAsync(tableEntity, GetUpdateMode(entity, mode), cancellationToken);

        if (entity is IChangeTracking changeTracking)
        {
            changeTracking.AcceptChanges();
        }
    }

    public override async Task<TBase?> GetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        Response<TableEntity> result = await client.GetEntityAsync<TableEntity>(partitionKey, rowKey, EnsureDiscriminatorSelected(select), cancellationToken);
        return Materialize(result.Value);
    }

    public override async Task<(bool success, TBase? entity)> TryGetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        NullableResponse<TableEntity> result = await client.GetEntityIfExistsAsync<TableEntity>(partitionKey, rowKey, EnsureDiscriminatorSelected(select), cancellationToken);

        if (result.HasValue)
        {
            TBase? entity = Materialize(result.Value!);
            if (entity is not null)
            {
                return (true, entity);
            }
        }

        return (false, default);
    }

    public override async IAsyncEnumerable<TBase> QueryAsync(string? filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        TableClient client = await LazyClient;
        IEnumerable<string>? effectiveSelect = EnsureDiscriminatorSelected(select);

        await foreach (TableEntity tableEntity in client.QueryAsync<TableEntity>(filter, maxPerPage ?? Options.PageSize, effectiveSelect, cancellationToken))
        {
            TBase? entity = Materialize(tableEntity);
            if (entity is not null)
            {
                yield return entity;
            }
        }
    }

    internal override async IAsyncEnumerable<TBase> InternalQueryAsync(Expression<Func<TBase, bool>> filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (Options.OptimizeQueries)
        {
            List<Expression<Func<TBase, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<TBase, bool>> splitFilter in splitFilters)
                {
                    string odataFilter = TableClient.CreateQueryFilter(splitFilter);
                    await foreach (TBase entity in QueryAsync(odataFilter, maxPerPage, select, cancellationToken))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        string filterString = TableClient.CreateQueryFilter(filter);
        await foreach (TBase entity in QueryAsync(filterString, maxPerPage, select, cancellationToken))
        {
            yield return entity;
        }
    }

    internal override TBase? GetEntityOrDefault(string partitionKey, string rowKey, IEnumerable<string>? select)
    {
        TableClient client = LazySyncClient.Value;
        NullableResponse<TableEntity> result = client.GetEntityIfExists<TableEntity>(partitionKey, rowKey, EnsureDiscriminatorSelected(select));
        return result.HasValue ? Materialize(result.Value!) : default;
    }

    internal override IEnumerable<TBase> Query(string? filter, int? maxPerPage, IEnumerable<string>? select)
    {
        TableClient client = LazySyncClient.Value;
        IEnumerable<string>? effectiveSelect = EnsureDiscriminatorSelected(select);

        foreach (TableEntity tableEntity in client.Query<TableEntity>(filter, maxPerPage ?? Options.PageSize, effectiveSelect))
        {
            TBase? entity = Materialize(tableEntity);
            if (entity is not null)
            {
                yield return entity;
            }
        }
    }

    internal override IEnumerable<TBase> InternalQuery(Expression<Func<TBase, bool>> filter, int? maxPerPage, IEnumerable<string>? select)
    {
        if (Options.OptimizeQueries)
        {
            List<Expression<Func<TBase, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<TBase, bool>> splitFilter in splitFilters)
                {
                    string odataFilter = TableClient.CreateQueryFilter(splitFilter);
                    foreach (TBase entity in Query(odataFilter, maxPerPage, select))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        string filterString = TableClient.CreateQueryFilter(filter);
        foreach (TBase entity in Query(filterString, maxPerPage, select))
        {
            yield return entity;
        }
    }

    internal Task ExecuteInBulkInternalAsync(IEnumerable<TBase> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken)
    {
        return ExecuteInBulkAsync(entities, tableTransactionActionType, cancellationToken);
    }

    protected override async Task ExecuteInBulkAsync(IEnumerable<TBase> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken)
    {
        bool isUpdateOrUpsert = tableTransactionActionType is TableTransactionActionType.UpdateMerge
            or TableTransactionActionType.UpdateReplace
            or TableTransactionActionType.UpsertMerge
            or TableTransactionActionType.UpsertReplace;

        List<TableTransactionAction> actions = [];
        List<IChangeTracking>? trackedEntities = null;

        foreach (TBase entity in entities)
        {
            bool changesOnly = isUpdateOrUpsert && entity is IChangeTracking && Options.ChangesOnly;
            ITableEntity mapped = Mapper.ToTableEntity(entity, changesOnly);
            actions.Add(new TableTransactionAction(tableTransactionActionType, mapped, entity.ETag));

            if (entity is IChangeTracking changeTracking)
            {
                trackedEntities ??= [];
                trackedEntities.Add(changeTracking);
            }
        }

        await SubmitTransactionAsync(actions, TransactionSafety.Enabled, cancellationToken);

        if (trackedEntities is not null)
        {
            foreach (IChangeTracking trackedEntity in trackedEntities)
            {
                trackedEntity.AcceptChanges();
            }
        }
    }

    private IEnumerable<string>? EnsureDiscriminatorSelected(IEnumerable<string>? select)
    {
        if (select is null)
        {
            return null;
        }

        string discriminatorColumn = Mapper.DiscriminatorColumn;
        List<string> columns = [.. select];

        if (columns.Count > 0 && !columns.Contains(discriminatorColumn, StringComparer.Ordinal))
        {
            columns.Add(discriminatorColumn);
        }

        return columns;
    }

    private TBase? Materialize(TableEntity tableEntity)
    {
        TBase? entity = Mapper.FromTableEntity(tableEntity);

        if (entity is IChangeTracking changeTracking)
        {
            changeTracking.AcceptChanges();
        }

        return entity;
    }
}
