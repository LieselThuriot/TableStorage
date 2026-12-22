using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Microsoft.EntityFrameworkCore.Update;
using TableStorage.EntityFrameworkCore.Metadata;

namespace TableStorage.EntityFrameworkCore.Storage;

public sealed class TableStorageBackend(TableStorageClientProvider clientProvider) : IStorageBackend
{
    public string StorageKind => TableStorageAnnotationNames.TableKind;

    public bool CanHandle(IReadOnlyEntityType entityType)
        => TableStorageEntityTypeValidator.Instance.CanHandle(entityType);

    public void ValidateEntityType(IEntityType entityType, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
        => TableStorageEntityTypeValidator.Instance.ValidateEntityType(entityType, logger);

    public bool? CanConnect()
    {
        TableServiceClient? client = clientProvider.ServiceClient;
        if (client is null)
        {
            return null;
        }

        try
        {
            _ = client.GetProperties();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<bool?> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        TableServiceClient? client = clientProvider.ServiceClient;
        if (client is null)
        {
            return null;
        }

        try
        {
            _ = await client.GetPropertiesAsync(cancellationToken);
            return true;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public bool EnsureCreated(IReadOnlyModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> tableNames = GetDistinctTableNames(model);
        if (tableNames.Count == 0)
        {
            return false;
        }

        TableServiceClient client = clientProvider.GetRequiredServiceClient();
        bool created = false;

        foreach (string tableName in tableNames)
        {
            try
            {
                _ = client.CreateTable(tableName);
                created = true;
            }
            catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode != TableErrorCode.TableBeingDeleted)
            {
                // Table already exists.
            }
        }

        return created;
    }

    public async Task<bool> EnsureCreatedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> tableNames = GetDistinctTableNames(model);
        if (tableNames.Count == 0)
        {
            return false;
        }

        TableServiceClient client = clientProvider.GetRequiredServiceClient();
        bool created = false;

        foreach (string tableName in tableNames)
        {
            try
            {
                _ = await client.CreateTableAsync(tableName, cancellationToken);
                created = true;
            }
            catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode != TableErrorCode.TableBeingDeleted)
            {
                // Table already exists.
            }
        }

        return created;
    }

    public bool EnsureDeleted(IReadOnlyModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> tableNames = GetDistinctTableNames(model);
        if (tableNames.Count == 0)
        {
            return false;
        }

        TableServiceClient client = clientProvider.GetRequiredServiceClient();
        bool deleted = false;

        foreach (string tableName in tableNames)
        {
            try
            {
                Response response = client.DeleteTable(tableName);
                if (response.Status != 404)
                {
                    deleted = true;
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Table did not exist.
            }
        }

        return deleted;
    }

    public async Task<bool> EnsureDeletedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> tableNames = GetDistinctTableNames(model);
        if (tableNames.Count == 0)
        {
            return false;
        }

        TableServiceClient client = clientProvider.GetRequiredServiceClient();
        bool deleted = false;

        foreach (string tableName in tableNames)
        {
            try
            {
                Response response = await client.DeleteTableAsync(tableName, cancellationToken);
                if (response.Status != 404)
                {
                    deleted = true;
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Table did not exist.
            }
        }

        return deleted;
    }

    public int SaveChanges(IReadOnlyList<IUpdateEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return 0;
        }

        int affected = 0;
        TableOptions tableOptions = clientProvider.TableOptions;

        foreach (List<IUpdateEntry> tableEntries in GroupEntriesByTable(entries))
        {
            (List<TableTransactionAction> actions, Dictionary<TableTransactionAction, IUpdateEntry> actionToEntry) =
                BuildTransactionActions(tableEntries, tableOptions);

            if (actions.Count == 0)
            {
                continue;
            }

            ITableSetAccessor accessor = clientProvider.GetTableSetAccessor(tableEntries[0].EntityType);

            foreach (TableTransactionAction[] chunkActions in GetTransactionChunks(actions, tableOptions))
            {
                List<(TableTransactionAction Action, Response Response)> results;

                try
                {
                    results = accessor.SubmitTransactionWithResponses(chunkActions, TransactionSafety.Disabled);
                }
                catch (TableTransactionFailedException ex)
                {
                    throw MapTransactionException(ex, chunkActions, GetChunkEntries(chunkActions, actionToEntry));
                }
                catch (RequestFailedException ex)
                {
                    throw MapRequestException(ex, chunkActions, GetChunkEntries(chunkActions, actionToEntry));
                }

                ApplyResponses(results, actionToEntry);
                affected += results.Count;
            }
        }

        return affected;
    }

    public async Task<int> SaveChangesAsync(IReadOnlyList<IUpdateEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return 0;
        }

        int affected = 0;
        TableOptions tableOptions = clientProvider.TableOptions;

        foreach (List<IUpdateEntry> tableEntries in GroupEntriesByTable(entries))
        {
            (List<TableTransactionAction> actions, Dictionary<TableTransactionAction, IUpdateEntry> actionToEntry) =
                BuildTransactionActions(tableEntries, tableOptions);

            if (actions.Count == 0)
            {
                continue;
            }

            ITableSetAccessor accessor = clientProvider.GetTableSetAccessor(tableEntries[0].EntityType);

            foreach (TableTransactionAction[] chunkActions in GetTransactionChunks(actions, tableOptions))
            {
                List<(TableTransactionAction Action, Response Response)> results;

                try
                {
                    results = await accessor.SubmitTransactionWithResponsesAsync(chunkActions, TransactionSafety.Disabled, cancellationToken);
                }
                catch (TableTransactionFailedException ex)
                {
                    throw MapTransactionException(ex, chunkActions, GetChunkEntries(chunkActions, actionToEntry));
                }
                catch (RequestFailedException ex)
                {
                    throw MapRequestException(ex, chunkActions, GetChunkEntries(chunkActions, actionToEntry));
                }

                ApplyResponses(results, actionToEntry);
                affected += results.Count;
            }
        }

        return affected;
    }

    public async Task<TEntity?> ExecutePointReadAsync<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select,
        CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(partitionKey);
        ArgumentNullException.ThrowIfNull(rowKey);

        bool isTph = entityType.IsTphHierarchy();
        if (!isTph && !HasValueConverters(entityType))
        {
            ITableSetQueryAccessor<TEntity> accessor = (ITableSetQueryAccessor<TEntity>)clientProvider.GetTableSetAccessor(entityType);
            return await accessor.GetEntityOrDefaultAsync(partitionKey, rowKey, select, cancellationToken);
        }

        TableClient client = await clientProvider.GetTableClientAsync(entityType.GetTableName());
        IEnumerable<string>? effectiveSelect = isTph ? EnsureDiscriminatorSelected(entityType, select) : select;
        NullableResponse<TableEntity> response = await client.GetEntityIfExistsAsync<TableEntity>(partitionKey, rowKey, effectiveSelect, cancellationToken);
        return response.HasValue ? TryMaterializeFromTableEntity<TEntity>(entityType, response.Value!, isTph) : null;
    }

    public TEntity? ExecutePointRead<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(partitionKey);
        ArgumentNullException.ThrowIfNull(rowKey);

        bool isTph = entityType.IsTphHierarchy();
        if (!isTph && !HasValueConverters(entityType))
        {
            ITableSetQueryAccessor<TEntity> accessor = (ITableSetQueryAccessor<TEntity>)clientProvider.GetTableSetAccessor(entityType);
            return accessor.GetEntityOrDefault(partitionKey, rowKey, select);
        }

        TableClient client = clientProvider.GetTableClientSync(entityType.GetTableName());
        IEnumerable<string>? effectiveSelect = isTph ? EnsureDiscriminatorSelected(entityType, select) : select;
        NullableResponse<TableEntity> response = client.GetEntityIfExists<TableEntity>(partitionKey, rowKey, effectiveSelect);
        return response.HasValue ? TryMaterializeFromTableEntity<TEntity>(entityType, response.Value!, isTph) : null;
    }

    public async IAsyncEnumerable<TEntity> ExecuteQueryAsync<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        IEnumerable<string>? select,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityType);

        if (limit <= 0)
        {
            yield break;
        }

        int? maxPerPage = ComputeMaxPerPage(limit);
        bool isTph = entityType.IsTphHierarchy();
        int yielded = 0;

        if (!isTph && !HasValueConverters(entityType))
        {
            ITableSetQueryAccessor<TEntity> accessor = (ITableSetQueryAccessor<TEntity>)clientProvider.GetTableSetAccessor(entityType);
            await foreach (TEntity entity in accessor.QueryAsync(filter, maxPerPage, select, cancellationToken))
            {
                yield return entity;

                if (limit.HasValue && ++yielded >= limit.Value)
                {
                    yield break;
                }
            }

            yield break;
        }

        string? discriminatorFilter = null;
        if (isTph)
        {
            discriminatorFilter = TableEntityODataFilterTranslator.BuildDiscriminatorFilter(entityType, out bool hasConcreteTypes);
            if (!hasConcreteTypes)
            {
                yield break;
            }
        }

        string? userFilter = filter is null ? null : TableEntityODataFilterTranslator.Translate(entityType, filter);
        string? odataFilter = TableEntityODataFilterTranslator.CombineFilters(discriminatorFilter, userFilter);
        IEnumerable<string>? effectiveSelect = isTph ? EnsureDiscriminatorSelected(entityType, select) : select;
        TableClient client = await clientProvider.GetTableClientAsync(entityType.GetTableName());

        await foreach (TableEntity tableEntity in client.QueryAsync<TableEntity>(odataFilter, maxPerPage ?? clientProvider.TableOptions.PageSize, effectiveSelect, cancellationToken))
        {
            TEntity? materialized = TryMaterializeFromTableEntity<TEntity>(entityType, tableEntity, isTph);
            if (materialized is null)
            {
                continue;
            }

            yield return materialized;

            if (limit.HasValue && ++yielded >= limit.Value)
            {
                yield break;
            }
        }
    }

    public IEnumerable<TEntity> ExecuteQuery<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        IEnumerable<string>? select)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityType);

        if (limit <= 0)
        {
            yield break;
        }

        int? maxPerPage = ComputeMaxPerPage(limit);
        bool isTph = entityType.IsTphHierarchy();
        int yielded = 0;

        if (!isTph && !HasValueConverters(entityType))
        {
            ITableSetQueryAccessor<TEntity> accessor = (ITableSetQueryAccessor<TEntity>)clientProvider.GetTableSetAccessor(entityType);
            foreach (TEntity entity in accessor.Query(filter, maxPerPage, select))
            {
                yield return entity;

                if (limit.HasValue && ++yielded >= limit.Value)
                {
                    yield break;
                }
            }

            yield break;
        }

        string? discriminatorFilter = null;
        if (isTph)
        {
            discriminatorFilter = TableEntityODataFilterTranslator.BuildDiscriminatorFilter(entityType, out bool hasConcreteTypes);
            if (!hasConcreteTypes)
            {
                yield break;
            }
        }

        string? userFilter = filter is null ? null : TableEntityODataFilterTranslator.Translate(entityType, filter);
        string? odataFilter = TableEntityODataFilterTranslator.CombineFilters(discriminatorFilter, userFilter);
        IEnumerable<string>? effectiveSelect = isTph ? EnsureDiscriminatorSelected(entityType, select) : select;
        TableClient client = clientProvider.GetTableClientSync(entityType.GetTableName());

        foreach (TableEntity tableEntity in client.Query<TableEntity>(odataFilter, maxPerPage ?? clientProvider.TableOptions.PageSize, effectiveSelect))
        {
            TEntity? materialized = TryMaterializeFromTableEntity<TEntity>(entityType, tableEntity, isTph);
            if (materialized is null)
            {
                continue;
            }

            yield return materialized;

            if (limit.HasValue && ++yielded >= limit.Value)
            {
                yield break;
            }
        }
    }

    private int? ComputeMaxPerPage(int? limit)
    {
        if (!limit.HasValue)
        {
            return null;
        }

        return clientProvider.TableOptions.PageSize is int pageSize
            ? Math.Min(limit.Value, pageSize)
            : limit.Value;
    }

    private static IEnumerable<string>? EnsureDiscriminatorSelected(IReadOnlyEntityType entityType, IEnumerable<string>? select)
    {
        if (select is null)
        {
            return null;
        }

        IReadOnlyProperty? discriminatorProperty = entityType.FindDiscriminatorProperty();
        if (discriminatorProperty is null)
        {
            return select;
        }

        string discriminatorColumn = GetDiscriminatorColumnName(entityType, discriminatorProperty);
        List<string> columns = [.. select];
        if (!columns.Contains(discriminatorColumn, StringComparer.Ordinal))
        {
            columns.Add(discriminatorColumn);
        }

        return columns;
    }

    private static string GetDiscriminatorColumnName(IReadOnlyEntityType entityType, IReadOnlyProperty discriminatorProperty)
    {
        string name = discriminatorProperty.Name;
        if (string.Equals(name, entityType.GetPartitionKeyPropertyName(), StringComparison.Ordinal)
            || string.Equals(name, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
        {
            return nameof(ITableEntity.PartitionKey);
        }

        if (string.Equals(name, entityType.GetRowKeyPropertyName(), StringComparison.Ordinal)
            || string.Equals(name, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
        {
            return nameof(ITableEntity.RowKey);
        }

        return name;
    }

    private static IReadOnlyEntityType? ResolveConcreteEntityType(
        IReadOnlyEntityType queryEntityType,
        TableEntity tableEntity,
        out object? discriminatorValue)
    {
        IReadOnlyProperty? discriminatorProperty = queryEntityType.FindDiscriminatorProperty();
        if (discriminatorProperty is null)
        {
            discriminatorValue = null;
            return queryEntityType.IsAbstract() ? null : queryEntityType;
        }

        string discriminatorColumn = GetDiscriminatorColumnName(queryEntityType, discriminatorProperty);
        object? rawValue;
        if (string.Equals(discriminatorColumn, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
        {
            rawValue = tableEntity.PartitionKey;
        }
        else if (string.Equals(discriminatorColumn, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
        {
            rawValue = tableEntity.RowKey;
        }
        else if (!tableEntity.TryGetValue(discriminatorColumn, out rawValue))
        {
            rawValue = null;
        }

        discriminatorValue = ConvertFromProviderValue(rawValue, discriminatorProperty);

        foreach (IReadOnlyEntityType candidate in queryEntityType.GetDerivedTypesInclusive())
        {
            if (candidate.IsAbstract())
            {
                continue;
            }

            if (Equals(candidate.GetDiscriminatorValue(), discriminatorValue))
            {
                return candidate;
            }
        }

        return null;
    }

    private static TEntity? TryMaterializeFromTableEntity<TEntity>(
        IReadOnlyEntityType entityType,
        TableEntity tableEntity,
        bool isTph)
        where TEntity : class
    {
        IReadOnlyEntityType concreteEntityType;
        if (isTph)
        {
            IReadOnlyEntityType? resolved = ResolveConcreteEntityType(entityType, tableEntity, out object? discriminatorValue);
            if (resolved is null)
            {
                if (entityType.BaseType is not null)
                {
                    return null;
                }

                throw new InvalidOperationException(
                    $"Unable to materialize entity in hierarchy '{entityType.GetRootType().DisplayName()}' for unrecognized discriminator value '{discriminatorValue ?? "<null>"}'.");
            }

            concreteEntityType = resolved;
        }
        else
        {
            concreteEntityType = entityType;
        }

        object instance = Activator.CreateInstance(concreteEntityType.ClrType)!;
        string pkPropName = concreteEntityType.GetPartitionKeyPropertyName();
        string rkPropName = concreteEntityType.GetRowKeyPropertyName();

        if (instance is ITableEntity directTableEntity)
        {
            directTableEntity.PartitionKey = tableEntity.PartitionKey;
            directTableEntity.RowKey = tableEntity.RowKey;
            directTableEntity.Timestamp = tableEntity.Timestamp;
            directTableEntity.ETag = tableEntity.ETag;
        }

        foreach (IReadOnlyProperty property in concreteEntityType.GetProperties())
        {
            PropertyInfo? clrProperty = property.PropertyInfo;
            if (clrProperty is null || !clrProperty.CanWrite)
            {
                continue;
            }

            string name = property.Name;

            if (string.Equals(name, nameof(ITableEntity.ETag), StringComparison.Ordinal))
            {
                clrProperty.SetValue(instance, tableEntity.ETag);
                continue;
            }

            if (string.Equals(name, nameof(ITableEntity.Timestamp), StringComparison.Ordinal))
            {
                clrProperty.SetValue(instance, tableEntity.Timestamp);
                continue;
            }

            object? rawValue;
            if (string.Equals(name, pkPropName, StringComparison.Ordinal) || string.Equals(name, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
            {
                rawValue = tableEntity.PartitionKey;
            }
            else if (string.Equals(name, rkPropName, StringComparison.Ordinal) || string.Equals(name, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
            {
                rawValue = tableEntity.RowKey;
            }
            else if (!tableEntity.TryGetValue(name, out rawValue))
            {
                continue;
            }

            object? convertedValue = ConvertFromProviderValue(rawValue, property);
            if (convertedValue is not null || !property.ClrType.IsValueType || Nullable.GetUnderlyingType(property.ClrType) is not null)
            {
                clrProperty.SetValue(instance, convertedValue);
            }
        }

        if (instance is IChangeTracking tracked)
        {
            tracked.AcceptChanges();
        }

        return (TEntity)instance;
    }

    private static object? ConvertFromProviderValue(object? rawValue, IReadOnlyProperty property)
    {
        ValueConverter? converter = GetValueConverter(property);
        if (converter is not null)
        {
            if (rawValue is null && !converter.ConvertsNulls)
            {
                return null;
            }

            object? providerValue = rawValue;
            if (providerValue is not null && !converter.ProviderClrType.IsInstanceOfType(providerValue))
            {
                Type providerTarget = Nullable.GetUnderlyingType(converter.ProviderClrType) ?? converter.ProviderClrType;
                providerValue = Convert.ChangeType(providerValue, providerTarget, CultureInfo.InvariantCulture);
            }

            return converter.ConvertFromProvider(providerValue);
        }

        if (rawValue is null)
        {
            return null;
        }

        Type targetType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        if (targetType.IsInstanceOfType(rawValue))
        {
            return rawValue;
        }

        if (targetType.IsEnum)
        {
            return rawValue is string enumStr
                ? Enum.Parse(targetType, enumStr, ignoreCase: false)
                : Enum.ToObject(targetType, rawValue);
        }

        if (targetType == typeof(DateTime) && rawValue is DateTimeOffset dto)
        {
            return dto.UtcDateTime;
        }

        if (targetType == typeof(DateTimeOffset) && rawValue is DateTime dt)
        {
            return new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc));
        }

        return Convert.ChangeType(rawValue, targetType, CultureInfo.InvariantCulture);
    }

    private List<string> GetDistinctTableNames(IReadOnlyModel model)
    {
        HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
        List<string> tableNames = [];

        foreach (IReadOnlyEntityType entityType in model.GetEntityTypes())
        {
            if (!CanHandle(entityType))
            {
                continue;
            }

            string tableName = entityType.GetTableName();
            if (seen.Add(tableName))
            {
                tableNames.Add(tableName);
            }
        }

        return tableNames;
    }

    private static List<List<IUpdateEntry>> GroupEntriesByTable(IReadOnlyList<IUpdateEntry> entries)
    {
        Dictionary<string, List<IUpdateEntry>> byTable = [with(StringComparer.OrdinalIgnoreCase)];
        List<List<IUpdateEntry>> groups = [];

        foreach (IUpdateEntry entry in entries)
        {
            string tableName = entry.EntityType.GetTableName();
            if (!byTable.TryGetValue(tableName, out List<IUpdateEntry>? bucket))
            {
                bucket = [];
                byTable[tableName] = bucket;
                groups.Add(bucket);
            }

            bucket.Add(entry);
        }

        return groups;
    }

    private static (List<TableTransactionAction> Actions, Dictionary<TableTransactionAction, IUpdateEntry> ActionToEntry) BuildTransactionActions(
        List<IUpdateEntry> entries,
        TableOptions tableOptions)
    {
        List<TableTransactionAction> actions = [];
        Dictionary<TableTransactionAction, IUpdateEntry> actionToEntry = new(entries.Count, ReferenceEqualityComparer.Instance);

        foreach (IUpdateEntry entry in entries)
        {
            TableTransactionAction? action = BuildTransactionAction(entry, tableOptions);
            if (action is not null)
            {
                actions.Add(action);
                actionToEntry[action] = entry;
            }
        }

        return (actions, actionToEntry);
    }

    private static TableTransactionAction? BuildTransactionAction(IUpdateEntry entry, TableOptions tableOptions)
    {
        IEntityType entityType = entry.EntityType;
        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();
        IProperty? etagProperty = entityType.FindProperty(nameof(ITableEntity.ETag));
        bool isTph = entityType.IsTphHierarchy();

        switch (entry.EntityState)
        {
            case EntityState.Added:
                {
                    if (!isTph && !HasValueConverters(entityType) && entry.ToEntityEntry().Entity is ITableEntity directEntity)
                    {
                        return new TableTransactionAction(TableTransactionActionType.Add, directEntity);
                    }

                    TableEntity convertedEntity = BuildFullTableEntity(entry, entityType, pkPropName, rkPropName, ifMatch: null);
                    return new TableTransactionAction(TableTransactionActionType.Add, convertedEntity);
                }

            case EntityState.Modified:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    bool useMerge = tableOptions.ChangesOnly || tableOptions.TableMode == TableUpdateMode.Merge;

                    if (useMerge)
                    {
                        TableEntity? partialEntity = BuildPartialTableEntity(entry, entityType, pkPropName, rkPropName, ifMatch);
                        if (partialEntity is null)
                        {
                            return null;
                        }

                        return new TableTransactionAction(TableTransactionActionType.UpdateMerge, partialEntity, ifMatch);
                    }

                    if (!isTph && !HasValueConverters(entityType) && entry.ToEntityEntry().Entity is ITableEntity directEntity)
                    {
                        return new TableTransactionAction(TableTransactionActionType.UpdateReplace, directEntity, ifMatch);
                    }

                    TableEntity convertedEntity = BuildFullTableEntity(entry, entityType, pkPropName, rkPropName, ifMatch);
                    return new TableTransactionAction(TableTransactionActionType.UpdateReplace, convertedEntity, ifMatch);
                }

            case EntityState.Deleted:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    (string pk, string rk) = GetPartitionAndRowKeys(entry, entityType, pkPropName, rkPropName);
                    TableEntity deleteEntity = new(pk, rk) { ETag = ifMatch };
                    return new TableTransactionAction(TableTransactionActionType.Delete, deleteEntity, ifMatch);
                }

            default:
                return null;
        }
    }

    private static (string PartitionKey, string RowKey) GetPartitionAndRowKeys(
        IUpdateEntry entry,
        IEntityType entityType,
        string pkPropName,
        string rkPropName)
    {
        IProperty pkProperty = entityType.FindProperty(pkPropName)
            ?? throw new InvalidOperationException($"Partition key property '{pkPropName}' was not found on entity type '{entityType.DisplayName()}'.");
        IProperty rkProperty = entityType.FindProperty(rkPropName)
            ?? throw new InvalidOperationException($"Row key property '{rkPropName}' was not found on entity type '{entityType.DisplayName()}'.");

        object? pkValue = ConvertPropertyValue(entry.GetCurrentValue(pkProperty), pkProperty);
        object? rkValue = ConvertPropertyValue(entry.GetCurrentValue(rkProperty), rkProperty);

        string pk = pkValue as string
            ?? throw new InvalidOperationException($"Partition key property '{pkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");
        string rk = rkValue as string
            ?? throw new InvalidOperationException($"Row key property '{rkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");

        return (pk, rk);
    }

    private static TableEntity BuildFullTableEntity(
        IUpdateEntry entry,
        IEntityType entityType,
        string pkPropName,
        string rkPropName,
        ETag? ifMatch)
    {
        (string pk, string rk) = GetPartitionAndRowKeys(entry, entityType, pkPropName, rkPropName);
        TableEntity tableEntity = new(pk, rk);

        if (ifMatch.HasValue)
        {
            tableEntity.ETag = ifMatch.Value;
        }

        IProperty? discriminatorProperty = entityType.FindDiscriminatorProperty();

        foreach (IProperty property in entityType.GetProperties())
        {
            if (IsSystemOrKeyProperty(property.Name, pkPropName, rkPropName))
            {
                continue;
            }

            object? currentValue = entry.GetCurrentValue(property);
            if (currentValue is null && ReferenceEquals(property, discriminatorProperty))
            {
                currentValue = entityType.GetDiscriminatorValue();
            }

            object? value = ConvertPropertyValue(currentValue, property);
            if (value is not null)
            {
                tableEntity[property.Name] = value;
            }
        }

        return tableEntity;
    }

    private static TableEntity? BuildPartialTableEntity(
        IUpdateEntry entry,
        IEntityType entityType,
        string pkPropName,
        string rkPropName,
        ETag ifMatch)
    {
        (string pk, string rk) = GetPartitionAndRowKeys(entry, entityType, pkPropName, rkPropName);
        TableEntity tableEntity = new(pk, rk) { ETag = ifMatch };
        bool hasModifiedProperty = false;

        foreach (IProperty property in entityType.GetProperties())
        {
            if (IsSystemOrKeyProperty(property.Name, pkPropName, rkPropName))
            {
                continue;
            }

            if (!entry.IsModified(property))
            {
                continue;
            }

            tableEntity[property.Name] = ConvertPropertyValue(entry.GetCurrentValue(property), property);
            hasModifiedProperty = true;
        }

        return hasModifiedProperty ? tableEntity : null;
    }

    private static bool IsSystemOrKeyProperty(string propertyName, string pkPropName, string rkPropName)
        => string.Equals(propertyName, pkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, rkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.RowKey), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.ETag), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.Timestamp), StringComparison.Ordinal);

    private static ETag GetIfMatchETag(IUpdateEntry entry, IProperty? etagProperty)
    {
        if (etagProperty is not null)
        {
            object? originalValue = entry.GetOriginalValue(etagProperty);
            if (originalValue is ETag etag && etag != default)
            {
                return etag;
            }
        }

        if (entry.ToEntityEntry().Entity is ITableEntity tableEntity && tableEntity.ETag != default)
        {
            return tableEntity.ETag;
        }

        return ETag.All;
    }

    private static bool HasValueConverters(IReadOnlyEntityType entityType)
    {
        foreach (IReadOnlyProperty property in entityType.GetProperties())
        {
            if (GetValueConverter(property) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private static ValueConverter? GetValueConverter(IReadOnlyProperty property)
        => property.GetValueConverter() ?? property.FindTypeMapping()?.Converter;

    private static object? ConvertPropertyValue(object? value, IProperty property)
    {
        ValueConverter? converter = GetValueConverter(property);
        if (converter is null)
        {
            return value;
        }

        return value is null && !converter.ConvertsNulls
            ? null
            : converter.ConvertToProvider(value);
    }

    private static void ApplyResponses(
        List<(TableTransactionAction Action, Response Response)> results,
        Dictionary<TableTransactionAction, IUpdateEntry> actionToEntry)
    {
        foreach ((TableTransactionAction action, Response response) in results)
        {
            if (!actionToEntry.TryGetValue(action, out IUpdateEntry? entry))
            {
                continue;
            }

            if (entry.EntityState is EntityState.Added or EntityState.Modified)
            {
                IProperty? etagProperty = entry.EntityType.FindProperty(nameof(ITableEntity.ETag));
                if (etagProperty is not null && response.Headers.ETag is { } newETag)
                {
                    entry.SetStoreGeneratedValue(etagProperty, newETag);
                }
            }

            if (entry.ToEntityEntry().Entity is IChangeTracking trackedEntity)
            {
                trackedEntity.AcceptChanges();
            }
        }
    }

    private static IEnumerable<TableTransactionAction[]> GetTransactionChunks(
        List<TableTransactionAction> actions,
        TableOptions tableOptions)
    {
        switch (tableOptions.TransactionSafety)
        {
            case TransactionSafety.Disabled:
                yield return [.. actions];
                yield break;

            case TransactionSafety.Enabled:
                foreach (IGrouping<string, TableTransactionAction> partition in actions.GroupBy(static x => x.Entity.PartitionKey))
                {
                    foreach (TableTransactionAction[] chunk in Enumerable.Chunk(partition, tableOptions.TransactionChunkSize))
                    {
                        if (chunk.Length > 0)
                        {
                            yield return chunk;
                        }
                    }
                }

                yield break;

            default:
                throw new NotSupportedException($"Transaction safety mode '{tableOptions.TransactionSafety}' is not supported.");
        }
    }

    private static List<IUpdateEntry> GetChunkEntries(
        TableTransactionAction[] chunkActions,
        Dictionary<TableTransactionAction, IUpdateEntry> actionToEntry)
    {
        List<IUpdateEntry> chunkEntries = [with(chunkActions.Length)];
        foreach (TableTransactionAction action in chunkActions)
        {
            if (actionToEntry.TryGetValue(action, out IUpdateEntry? entry))
            {
                chunkEntries.Add(entry);
            }
        }

        return chunkEntries;
    }

    private static DbUpdateException MapTransactionException(
        TableTransactionFailedException ex,
        IReadOnlyList<TableTransactionAction> actions,
        IReadOnlyList<IUpdateEntry> entries)
    {
        if (ex.Status == 412)
        {
            return new DbUpdateConcurrencyException(ex.Message, ex, entries);
        }

        if (ex.Status == 404 && ex.ErrorCode != TableErrorCode.TableNotFound)
        {
            if (ex.FailedTransactionActionIndex is int failedIndex
                && failedIndex >= 0
                && failedIndex < actions.Count)
            {
                if (IsUpdateOrDelete(actions[failedIndex].ActionType))
                {
                    return new DbUpdateConcurrencyException(ex.Message, ex, entries);
                }
            }
            else if (HasUpdateOrDelete(actions))
            {
                return new DbUpdateConcurrencyException(ex.Message, ex, entries);
            }
        }

        return new DbUpdateException(ex.Message, ex, entries);
    }

    private static DbUpdateException MapRequestException(
        RequestFailedException ex,
        IReadOnlyList<TableTransactionAction> actions,
        IReadOnlyList<IUpdateEntry> entries)
    {
        if (ex.Status == 412
            || (ex.Status == 404 && ex.ErrorCode != TableErrorCode.TableNotFound && HasUpdateOrDelete(actions)))
        {
            return new DbUpdateConcurrencyException(ex.Message, ex, entries);
        }

        return new DbUpdateException(ex.Message, ex, entries);
    }

    private static bool HasUpdateOrDelete(IReadOnlyList<TableTransactionAction> actions)
    {
        foreach (TableTransactionAction action in actions)
        {
            if (IsUpdateOrDelete(action.ActionType))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsUpdateOrDelete(TableTransactionActionType actionType)
        => actionType is TableTransactionActionType.UpdateMerge
            or TableTransactionActionType.UpdateReplace
            or TableTransactionActionType.Delete;
}