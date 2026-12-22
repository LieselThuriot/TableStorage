using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace TableStorage.EntityFrameworkCore.Storage;

internal interface ITableSetAccessor
{
    public object TableSet { get; }

    public Task<List<(TableTransactionAction Action, Response Response)>> SubmitTransactionWithResponsesAsync(
        IEnumerable<TableTransactionAction> transactionActions,
        TransactionSafety transactionSafety,
        CancellationToken cancellationToken = default);

    public List<(TableTransactionAction Action, Response Response)> SubmitTransactionWithResponses(
        IEnumerable<TableTransactionAction> transactionActions,
        TransactionSafety transactionSafety);

    public Task<TableClient> GetClientAsync();

    public TableClient GetClientSync();
}

internal interface ITableSetQueryAccessor<TEntity> : ITableSetAccessor
    where TEntity : class
{
    public Task<TEntity?> GetEntityOrDefaultAsync(
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select,
        CancellationToken cancellationToken = default);

    public TEntity? GetEntityOrDefault(
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select);

    public IAsyncEnumerable<TEntity> QueryAsync(
        Expression<Func<TEntity, bool>>? filter,
        int? maxPerPage,
        IEnumerable<string>? select,
        CancellationToken cancellationToken = default);

    public IEnumerable<TEntity> Query(
        Expression<Func<TEntity, bool>>? filter,
        int? maxPerPage,
        IEnumerable<string>? select);
}

public sealed class TableStorageClientProvider
{
    private const int MaxCachedServiceClients = 64;
    private static readonly ConcurrentDictionary<string, TableServiceClient> s_serviceClientCache = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<TableServiceClient, ConcurrentDictionary<CreateIfNotExistsMode, TableStorageFactory>> s_factoryCache = [];
    private static readonly ConcurrentDictionary<Type, Func<TableStorageFactory, string, TableOptions, Func<Type, ModelInfo>, ITableSetAccessor>> s_tableSetFactoryCache = new();
    private static readonly MethodInfo s_createDefaultMethod = typeof(TableStorageClientProvider).GetMethod(nameof(CreateDefaultTableSet), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_createChangeTrackingMethod = typeof(TableStorageClientProvider).GetMethod(nameof(CreateChangeTrackingTableSet), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly IModel _model;
    private readonly Lazy<TableStorageFactory> _factory;
    private readonly ConcurrentDictionary<(string TableName, Type ClrType), ITableSetAccessor> _tableSets = new();

    public TableStorageClientProvider(IDbContextOptions contextOptions, IModel model)
    {
        ArgumentNullException.ThrowIfNull(contextOptions);
        ArgumentNullException.ThrowIfNull(model);

        _model = model;
        TableStorageOptionsExtension? extension = contextOptions.FindExtension<TableStorageOptionsExtension>();
        TableOptions = extension?.CreateTableOptions() ?? new TableOptions();
        ServiceClient = ResolveServiceClient(contextOptions, extension);
        _factory = new Lazy<TableStorageFactory>(() => GetOrCreateFactory(GetRequiredServiceClient(), TableOptions.CreateTableIfNotExists));
    }

    public TableServiceClient? ServiceClient { get; }

    public TableOptions TableOptions { get; }

    public TableServiceClient GetRequiredServiceClient()
        => ServiceClient
            ?? throw new InvalidOperationException(
                "No Azure Table Storage TableServiceClient is configured. Configure a connection string or TableServiceClient using UseTableStorage(...), or register a TableServiceClient in the application service provider.");

    internal Task<TableClient> GetTableClientAsync(string tableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);

        return _factory.Value.GetClient(tableName);
    }

    internal TableClient GetTableClientSync(string tableName)
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);

        return _factory.Value.GetClientSync(tableName);
    }

    internal ITableSetAccessor GetTableSetAccessor(IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        string tableName = entityType.GetTableName();
        Type clrType = entityType.ClrType;

        return _tableSets.GetOrAdd(
            (tableName, clrType),
            key =>
            {
                Func<TableStorageFactory, string, TableOptions, Func<Type, ModelInfo>, ITableSetAccessor> factory =
                    s_tableSetFactoryCache.GetOrAdd(key.ClrType, CreateFactory);
                return factory(_factory.Value, key.TableName, TableOptions, GetModelInfo);
            });
    }

    public TableSet<T> GetTableSet<T>(string tableName)
        where T : class, ITableEntity, new()
    {
        ArgumentException.ThrowIfNullOrEmpty(tableName);

        ITableSetAccessor accessor = _tableSets.GetOrAdd(
            (tableName, typeof(T)),
            key =>
            {
                Func<TableStorageFactory, string, TableOptions, Func<Type, ModelInfo>, ITableSetAccessor> factory =
                    s_tableSetFactoryCache.GetOrAdd(key.ClrType, CreateFactory);
                return factory(_factory.Value, key.TableName, TableOptions, GetModelInfo);
            });

        return (TableSet<T>)accessor.TableSet;
    }

    private ModelInfo GetModelInfo(Type type)
        => _model.FindEntityType(type)?.GetModelInfo()
            ?? new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type);

    private static TableStorageFactory GetOrCreateFactory(TableServiceClient client, CreateIfNotExistsMode mode)
    {
        ConcurrentDictionary<CreateIfNotExistsMode, TableStorageFactory> factoriesByMode = s_factoryCache.GetOrCreateValue(client);
        return factoriesByMode.GetOrAdd(mode, static (m, c) => new TableStorageFactory(c, m), client);
    }

    private static TableServiceClient? ResolveServiceClient(IDbContextOptions contextOptions, TableStorageOptionsExtension? extension)
    {
        if (extension?.ServiceClient is { } serviceClient)
        {
            return serviceClient;
        }

        if (!string.IsNullOrWhiteSpace(extension?.ConnectionString))
        {
            return GetOrAddServiceClient(extension.ConnectionString);
        }

        CoreOptionsExtension? coreOptions = contextOptions.FindExtension<CoreOptionsExtension>();
        return coreOptions?.ApplicationServiceProvider?.GetService<TableServiceClient>();
    }

    private static TableServiceClient GetOrAddServiceClient(string connectionString)
    {
        if (s_serviceClientCache.TryGetValue(connectionString, out TableServiceClient? existing))
        {
            return existing;
        }

        if (s_serviceClientCache.Count >= MaxCachedServiceClients)
        {
            s_serviceClientCache.Clear();
        }

        return s_serviceClientCache.GetOrAdd(connectionString, static cs => new TableServiceClient(cs));
    }

    private static Func<TableStorageFactory, string, TableOptions, Func<Type, ModelInfo>, ITableSetAccessor> CreateFactory(Type clrType)
    {
        bool hasChangeTracking = typeof(IChangeTracking).IsAssignableFrom(clrType);
        MethodInfo method = (hasChangeTracking ? s_createChangeTrackingMethod : s_createDefaultMethod).MakeGenericMethod(clrType);
        return method.CreateDelegate<Func<TableStorageFactory, string, TableOptions, Func<Type, ModelInfo>, ITableSetAccessor>>();
    }

    private static ITableSetAccessor CreateDefaultTableSet<T>(
        TableStorageFactory factory,
        string tableName,
        TableOptions options,
        Func<Type, ModelInfo> infoProvider)
        where T : class, ITableEntity, new()
        => new TableSetAccessor<T>(new DefaultTableSet<T>(factory, tableName, options, infoProvider));

    private static ITableSetAccessor CreateChangeTrackingTableSet<T>(
        TableStorageFactory factory,
        string tableName,
        TableOptions options,
        Func<Type, ModelInfo> infoProvider)
        where T : class, ITableEntity, IChangeTracking, new()
        => new TableSetAccessor<T>(new ChangeTrackingTableSet<T>(factory, tableName, options, infoProvider));

    private sealed class TableSetAccessor<T>(TableSet<T> tableSet) : ITableSetQueryAccessor<T>
        where T : class, ITableEntity, new()
    {
        public object TableSet => tableSet;

        public Task<List<(TableTransactionAction Action, Response Response)>> SubmitTransactionWithResponsesAsync(
            IEnumerable<TableTransactionAction> transactionActions,
            TransactionSafety transactionSafety,
            CancellationToken cancellationToken = default)
            => tableSet.SubmitTransactionWithResponsesAsync(transactionActions, transactionSafety, cancellationToken);

        public List<(TableTransactionAction Action, Response Response)> SubmitTransactionWithResponses(
            IEnumerable<TableTransactionAction> transactionActions,
            TransactionSafety transactionSafety)
            => tableSet.SubmitTransactionWithResponses(transactionActions, transactionSafety);

        public Task<TableClient> GetClientAsync() => tableSet.GetClientAsync();

        public TableClient GetClientSync() => tableSet.GetClientSync();

        public Task<T?> GetEntityOrDefaultAsync(
            string partitionKey,
            string rowKey,
            IEnumerable<string>? select,
            CancellationToken cancellationToken = default)
            => tableSet.GetEntityOrDefaultAsync(partitionKey, rowKey, select, cancellationToken);

        public T? GetEntityOrDefault(
            string partitionKey,
            string rowKey,
            IEnumerable<string>? select)
            => tableSet.GetEntityOrDefault(partitionKey, rowKey, select);

        public IAsyncEnumerable<T> QueryAsync(
            Expression<Func<T, bool>>? filter,
            int? maxPerPage,
            IEnumerable<string>? select,
            CancellationToken cancellationToken = default)
            => filter is null
                ? tableSet.QueryAsync((string?)null, maxPerPage, select, cancellationToken)
                : tableSet.QueryAsync(filter, maxPerPage, select, cancellationToken);

        public IEnumerable<T> Query(
            Expression<Func<T, bool>>? filter,
            int? maxPerPage,
            IEnumerable<string>? select)
            => filter is null
                ? tableSet.Query((string?)null, maxPerPage, select)
                : tableSet.Query(filter, maxPerPage, select);
    }
}