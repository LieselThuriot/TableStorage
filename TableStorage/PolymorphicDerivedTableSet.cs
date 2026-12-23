using System.Linq.Expressions;
using System.Runtime.CompilerServices;
using TableStorage.Linq;
using TableStorage.Visitors;

namespace TableStorage;

internal sealed class PolymorphicDerivedTableSet<TBase, TDerived> : TableSet<TDerived>
    where TBase : class, ITableEntity
    where TDerived : class, TBase
{
    private readonly PolymorphicTableSet<TBase> _parent;
    private readonly string? _discriminatorFilter;
    private readonly bool _hasDiscriminatorValues;

    internal PolymorphicDerivedTableSet(PolymorphicTableSet<TBase> parent)
        : base(parent.LazyClient, parent.LazySyncClient, parent.Name, parent.Options, parent.InfoProvider)
    {
        _parent = parent;
        IReadOnlyCollection<string> discriminatorValues = parent.Mapper.GetDiscriminatorValuesForType(typeof(TDerived));
        _hasDiscriminatorValues = discriminatorValues.Count > 0;
        _discriminatorFilter = BuildDiscriminatorFilter(parent.Mapper.DiscriminatorColumn, discriminatorValues);
    }

    public override IFilteredTableQueryable<TSubDerived> OfType<TSubDerived>() => _parent.OfType<TSubDerived>();

    protected override BulkOperation GetBulkOperation(BulkOperation? bulkOperation) => _parent.GetBulkOperationInternal(bulkOperation);

    public override Task AddEntityAsync(TDerived entity, CancellationToken cancellationToken = default)
        => _parent.AddEntityAsync(entity, cancellationToken);

    public override Task DeleteEntityAsync(TDerived entity, CancellationToken cancellationToken = default)
        => _parent.DeleteEntityAsync(entity, cancellationToken);

    internal override void StampPolymorphicDiscriminator(TableEntity entity, Type entityType, bool isUpsert)
        => _parent.StampPolymorphicDiscriminator(entity, entityType, isUpsert);

    public override Task UpdateEntityAsync(TDerived entity, ETag ifMatch, TableUpdateMode? mode, CancellationToken cancellationToken = default)
        => _parent.UpdateEntityAsync(entity, ifMatch, mode, cancellationToken);

    public override Task UpsertEntityAsync(TDerived entity, TableUpdateMode? mode, CancellationToken cancellationToken = default)
        => _parent.UpsertEntityAsync(entity, mode, cancellationToken);

    public override Task SubmitTransactionAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
        => _parent.SubmitTransactionAsync(transactionActions, transactionSafety, cancellationToken);

    internal override Task<List<(TableTransactionAction Action, Response Response)>> SubmitTransactionWithResponsesAsync(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety, CancellationToken cancellationToken = default)
        => _parent.SubmitTransactionWithResponsesAsync(transactionActions, transactionSafety, cancellationToken);

    internal override List<(TableTransactionAction Action, Response Response)> SubmitTransactionWithResponses(IEnumerable<TableTransactionAction> transactionActions, TransactionSafety transactionSafety)
        => _parent.SubmitTransactionWithResponses(transactionActions, transactionSafety);

    public override async Task<TDerived?> GetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        if (!_hasDiscriminatorValues)
        {
            throw new KeyNotFoundException($"Entity with PartitionKey '{partitionKey}' and RowKey '{rowKey}' is not of type '{typeof(TDerived).Name}'.");
        }

        TBase? entity = await _parent.GetEntityAsync(partitionKey, rowKey, select, cancellationToken);

        if (entity is TDerived derived)
        {
            return derived;
        }

        throw new KeyNotFoundException($"Entity with PartitionKey '{partitionKey}' and RowKey '{rowKey}' is not of type '{typeof(TDerived).Name}'.");
    }

    public override async Task<(bool success, TDerived? entity)> TryGetEntityAsync(string partitionKey, string rowKey, IEnumerable<string>? select, CancellationToken cancellationToken = default)
    {
        if (!_hasDiscriminatorValues)
        {
            return (false, default);
        }

        (bool success, TBase? entity) = await _parent.TryGetEntityAsync(partitionKey, rowKey, select, cancellationToken);

        if (success && entity is TDerived derived)
        {
            return (true, derived);
        }

        return (false, default);
    }

    internal override TDerived? GetEntityOrDefault(string partitionKey, string rowKey, IEnumerable<string>? select)
    {
        if (!_hasDiscriminatorValues)
        {
            return default;
        }

        TBase? entity = _parent.GetEntityOrDefault(partitionKey, rowKey, select);
        return entity as TDerived;
    }

    public override async IAsyncEnumerable<TDerived> QueryAsync(string? filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_hasDiscriminatorValues)
        {
            yield break;
        }

        string combinedFilter = CombineFilter(filter);
        await foreach (TBase entity in _parent.QueryAsync(combinedFilter, maxPerPage, select, cancellationToken))
        {
            if (entity is TDerived derived)
            {
                yield return derived;
            }
        }
    }

    internal override async IAsyncEnumerable<TDerived> InternalQueryAsync(Expression<Func<TDerived, bool>> filter, int? maxPerPage, IEnumerable<string>? select, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        if (!_hasDiscriminatorValues)
        {
            yield break;
        }

        if (Options.OptimizeQueries)
        {
            List<Expression<Func<TDerived, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<TDerived, bool>> splitFilter in splitFilters)
                {
                    string odataFilter = TableClient.CreateQueryFilter(splitFilter);
                    await foreach (TDerived entity in QueryAsync(odataFilter, maxPerPage, select, cancellationToken))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        string filterString = TableClient.CreateQueryFilter(filter);
        await foreach (TDerived entity in QueryAsync(filterString, maxPerPage, select, cancellationToken))
        {
            yield return entity;
        }
    }

    internal override IEnumerable<TDerived> Query(string? filter, int? maxPerPage, IEnumerable<string>? select)
    {
        if (!_hasDiscriminatorValues)
        {
            yield break;
        }

        string combinedFilter = CombineFilter(filter);
        foreach (TBase entity in _parent.Query(combinedFilter, maxPerPage, select))
        {
            if (entity is TDerived derived)
            {
                yield return derived;
            }
        }
    }

    internal override IEnumerable<TDerived> InternalQuery(Expression<Func<TDerived, bool>> filter, int? maxPerPage, IEnumerable<string>? select)
    {
        if (!_hasDiscriminatorValues)
        {
            yield break;
        }

        if (Options.OptimizeQueries)
        {
            List<Expression<Func<TDerived, bool>>>? splitFilters = PartitionKeySplitVisitor.TrySplit(filter);

            if (splitFilters is { Count: > 1 })
            {
                foreach (Expression<Func<TDerived, bool>> splitFilter in splitFilters)
                {
                    string odataFilter = TableClient.CreateQueryFilter(splitFilter);
                    foreach (TDerived entity in Query(odataFilter, maxPerPage, select))
                    {
                        yield return entity;
                    }
                }

                yield break;
            }
        }

        string filterString = TableClient.CreateQueryFilter(filter);
        foreach (TDerived entity in Query(filterString, maxPerPage, select))
        {
            yield return entity;
        }
    }

    protected override Task ExecuteInBulkAsync(IEnumerable<TDerived> entities, TableTransactionActionType tableTransactionActionType, CancellationToken cancellationToken)
        => _parent.ExecuteInBulkInternalAsync(entities, tableTransactionActionType, cancellationToken);

    private string CombineFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return _discriminatorFilter!;
        }

        return $"({_discriminatorFilter}) and ({filter})";
    }

    private static string? BuildDiscriminatorFilter(string discriminatorColumn, IReadOnlyCollection<string> discriminatorValues)
    {
        if (discriminatorValues.Count == 0)
        {
            return null;
        }

        if (discriminatorValues.Count == 1)
        {
            string value = discriminatorValues.First();
            return $"{discriminatorColumn} eq '{EscapeODataString(value)}'";
        }

        return "(" + string.Join(" or ", discriminatorValues.Select(value => $"{discriminatorColumn} eq '{EscapeODataString(value)}'")) + ")";
    }

    private static string EscapeODataString(string value)
    {
#if NET
        return value.Replace("'", "''", StringComparison.Ordinal);
#else
        return value.Replace("'", "''");
#endif
    }
}
