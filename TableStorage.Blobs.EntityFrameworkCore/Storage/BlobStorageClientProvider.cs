using System.Collections.Concurrent;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Specialized;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Metadata;

namespace TableStorage.Blobs.EntityFrameworkCore.Storage;

internal sealed class ConcreteBlobSerializer(
    Func<IBlobSerializer, string, object, BinaryData> serialize,
    Func<IBlobSerializer, string, Stream, CancellationToken, ValueTask<object?>> deserializeAsync,
    Func<IBlobSerializer, string, BinaryData, object?> deserializeSync)
{
    public BinaryData Serialize(IBlobSerializer serializer, string containerName, object entity)
        => serialize(serializer, containerName, entity);

    public ValueTask<object?> DeserializeAsync(IBlobSerializer serializer, string containerName, Stream content, CancellationToken cancellationToken)
        => deserializeAsync(serializer, containerName, content, cancellationToken);

    public object? DeserializeSync(IBlobSerializer serializer, string containerName, BinaryData content)
        => deserializeSync(serializer, containerName, content);
}

internal interface IBlobSetAccessor
{
    public object BlobSet { get; }

    public Task<ETag> AddEntityWithETagAsync(object entity, CancellationToken cancellationToken = default);

    public ETag AddEntityWithETag(object entity);

    public Task<ETag> UpdateEntityWithETagAsync(object entity, ETag ifMatch, CancellationToken cancellationToken = default);

    public ETag UpdateEntityWithETag(object entity, ETag ifMatch);

    public Task DeleteEntityWithETagAsync(string partitionKey, string rowKey, ETag ifMatch, CancellationToken cancellationToken = default);

    public void DeleteEntityWithETag(string partitionKey, string rowKey, ETag ifMatch);
}

internal interface IBlobSetQueryAccessor<TEntity> : IBlobSetAccessor
    where TEntity : class
{
    public Task<(TEntity? Entity, ETag ETag)> GetEntityOrDefaultWithETagAsync(
        string partitionKey,
        string rowKey,
        CancellationToken cancellationToken = default);

    public (TEntity? Entity, ETag ETag) GetEntityOrDefaultWithETag(
        string partitionKey,
        string rowKey);

    public IAsyncEnumerable<(TEntity Entity, ETag ETag)> QueryWithETagAsync(
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        CancellationToken cancellationToken = default);

    public IEnumerable<(TEntity Entity, ETag ETag)> QueryWithETag(
        Expression<Func<TEntity, bool>>? filter,
        int? limit);
}

public sealed class BlobStorageClientProvider
{
    private const int MaxCachedServiceClients = 64;
    private static readonly ConcurrentDictionary<string, BlobServiceClient> s_serviceClientCache = new(StringComparer.Ordinal);
    private static readonly ConditionalWeakTable<BlobServiceClient, ConcurrentDictionary<CreateIfNotExistsMode, BlobStorageFactory>> s_factoryCache = [];
    private static readonly ConcurrentDictionary<(Type ClrType, bool IsAppendBlob), Func<BlobStorageFactory, string, BlobOptions, Func<Type, ModelInfo>, IReadOnlyCollection<string>, IBlobSetAccessor>> s_blobSetFactoryCache = new();
    private static readonly ConcurrentDictionary<Type, ConcreteBlobSerializer> s_concreteSerializerCache = new();
    private static readonly MethodInfo s_createBlobSetMethod = typeof(BlobStorageClientProvider).GetMethod(nameof(CreateBlobSet), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_createAppendBlobSetMethod = typeof(BlobStorageClientProvider).GetMethod(nameof(CreateAppendBlobSet), BindingFlags.NonPublic | BindingFlags.Static)!;
    private static readonly MethodInfo s_createConcreteSerializerMethod = typeof(BlobStorageClientProvider).GetMethod(nameof(CreateConcreteSerializer), BindingFlags.NonPublic | BindingFlags.Static)!;

    private readonly IModel _model;
    private readonly Lazy<BlobStorageFactory> _factory;
    private readonly ConcurrentDictionary<(string ContainerName, Type ClrType, bool IsAppendBlob), IBlobSetAccessor> _blobSets = new();

    public BlobStorageClientProvider(IDbContextOptions contextOptions, IModel model)
    {
        ArgumentNullException.ThrowIfNull(contextOptions);
        ArgumentNullException.ThrowIfNull(model);

        _model = model;
        BlobStorageOptionsExtension? extension = contextOptions.FindExtension<BlobStorageOptionsExtension>();
        BlobOptions = extension?.CreateBlobOptions() ?? CreateDefaultBlobOptions();
        ServiceClient = ResolveServiceClient(contextOptions, extension);
        _factory = new Lazy<BlobStorageFactory>(() => GetOrCreateFactory(GetRequiredServiceClient(), BlobOptions.CreateContainerIfNotExists));
    }

    public BlobServiceClient? ServiceClient { get; }

    public BlobOptions BlobOptions { get; }

    public BlobServiceClient GetRequiredServiceClient()
        => ServiceClient
            ?? throw new InvalidOperationException(
                "No Azure Blob Storage BlobServiceClient is configured. Configure a connection string or BlobServiceClient using UseBlobStorage(...), or register a BlobServiceClient in the application service provider.");

    internal Task<BlobContainerClient> GetContainerClientAsync(string containerName)
        => _factory.Value.GetClient(containerName);

    internal BlobContainerClient GetContainerClientSync(string containerName)
        => _factory.Value.GetClientSync(containerName);

    internal static ConcreteBlobSerializer GetConcreteSerializer(Type concreteClrType)
        => s_concreteSerializerCache.GetOrAdd(
            concreteClrType,
            static type => (ConcreteBlobSerializer)s_createConcreteSerializerMethod.MakeGenericMethod(type).Invoke(null, null)!);

    private static ConcreteBlobSerializer CreateConcreteSerializer<T>()
        where T : class, IBlobEntity
        => new(
            static (serializer, containerName, entity) => serializer.Serialize(containerName, (T)entity),
            static async (serializer, containerName, content, cancellationToken) => await serializer.DeserializeAsync<T>(containerName, content, cancellationToken),
            static (serializer, containerName, content) => PolymorphicBlobHelpers.DeserializeSync<T>(serializer, containerName, content));

    internal IBlobSetAccessor GetBlobSetAccessor(IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        string containerName = entityType.GetBlobContainerName();
        Type clrType = entityType.ClrType;
        bool isAppendBlob = string.Equals(entityType.GetStorageKind(), TableStorageAnnotationNames.AppendBlobKind, StringComparison.Ordinal);

        return _blobSets.GetOrAdd(
            (containerName, clrType, isAppendBlob),
            key =>
            {
                Func<BlobStorageFactory, string, BlobOptions, Func<Type, ModelInfo>, IReadOnlyCollection<string>, IBlobSetAccessor> factory =
                    s_blobSetFactoryCache.GetOrAdd((key.ClrType, key.IsAppendBlob), CreateFactory);
                return factory(_factory.Value, key.ContainerName, BlobOptions, GetModelInfo, entityType.GetBlobTagPropertyNames());
            });
    }

    private ModelInfo GetModelInfo(Type type)
        => _model.FindEntityType(type)?.GetModelInfo()
            ?? new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type);

    private static BlobOptions CreateDefaultBlobOptions()
    {
        BlobOptions blobOptions = new();
        blobOptions.EnableCompilationAtRuntime();
        BlobStorageSetup.EnsureDefaultSerializer(blobOptions);
        return blobOptions;
    }

    private static BlobStorageFactory GetOrCreateFactory(BlobServiceClient client, CreateIfNotExistsMode mode)
    {
        ConcurrentDictionary<CreateIfNotExistsMode, BlobStorageFactory> factoriesByMode = s_factoryCache.GetOrCreateValue(client);
        return factoriesByMode.GetOrAdd(mode, static (m, c) => new BlobStorageFactory(c, m), client);
    }

    private static BlobServiceClient? ResolveServiceClient(IDbContextOptions contextOptions, BlobStorageOptionsExtension? extension)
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
        return coreOptions?.ApplicationServiceProvider?.GetService<BlobServiceClient>();
    }

    private static BlobServiceClient GetOrAddServiceClient(string connectionString)
    {
        if (s_serviceClientCache.TryGetValue(connectionString, out BlobServiceClient? existing))
        {
            return existing;
        }

        if (s_serviceClientCache.Count >= MaxCachedServiceClients)
        {
            s_serviceClientCache.Clear();
        }

        return s_serviceClientCache.GetOrAdd(connectionString, static cs => new BlobServiceClient(cs));
    }

    private static Func<BlobStorageFactory, string, BlobOptions, Func<Type, ModelInfo>, IReadOnlyCollection<string>, IBlobSetAccessor> CreateFactory((Type ClrType, bool IsAppendBlob) key)
    {
        MethodInfo method = (key.IsAppendBlob ? s_createAppendBlobSetMethod : s_createBlobSetMethod).MakeGenericMethod(key.ClrType);
        return method.CreateDelegate<Func<BlobStorageFactory, string, BlobOptions, Func<Type, ModelInfo>, IReadOnlyCollection<string>, IBlobSetAccessor>>();
    }

    private static IBlobSetAccessor CreateBlobSet<T>(
        BlobStorageFactory factory,
        string containerName,
        BlobOptions options,
        Func<Type, ModelInfo> infoProvider,
        IReadOnlyCollection<string> tags)
        where T : class, IBlobEntity
        => new BlobSetAccessor<T, BlobClient>(new BlobSet<T>(factory, containerName, options, infoProvider, tags));

    private static IBlobSetAccessor CreateAppendBlobSet<T>(
        BlobStorageFactory factory,
        string containerName,
        BlobOptions options,
        Func<Type, ModelInfo> infoProvider,
        IReadOnlyCollection<string> tags)
        where T : class, IBlobEntity
        => new BlobSetAccessor<T, AppendBlobClient>(new AppendBlobSet<T>(factory, containerName, options, infoProvider, tags));

    private sealed class BlobSetAccessor<T, TClient>(BaseBlobSet<T, TClient> blobSet) : IBlobSetQueryAccessor<T>
        where T : class, IBlobEntity
        where TClient : BlobBaseClient
    {
        public object BlobSet => blobSet;

        public Task<ETag> AddEntityWithETagAsync(object entity, CancellationToken cancellationToken = default)
            => blobSet.AddEntityWithETagAsync((T)entity, cancellationToken);

        public ETag AddEntityWithETag(object entity)
            => blobSet.AddEntityWithETag((T)entity);

        public Task<ETag> UpdateEntityWithETagAsync(object entity, ETag ifMatch, CancellationToken cancellationToken = default)
            => blobSet.UpdateEntityWithETagAsync((T)entity, ifMatch, cancellationToken);

        public ETag UpdateEntityWithETag(object entity, ETag ifMatch)
            => blobSet.UpdateEntityWithETag((T)entity, ifMatch);

        public Task DeleteEntityWithETagAsync(string partitionKey, string rowKey, ETag ifMatch, CancellationToken cancellationToken = default)
            => blobSet.DeleteEntityWithETagAsync(partitionKey, rowKey, ifMatch, cancellationToken);

        public void DeleteEntityWithETag(string partitionKey, string rowKey, ETag ifMatch)
            => blobSet.DeleteEntityWithETag(partitionKey, rowKey, ifMatch);

        public Task<(T? Entity, ETag ETag)> GetEntityOrDefaultWithETagAsync(
            string partitionKey,
            string rowKey,
            CancellationToken cancellationToken = default)
            => blobSet.GetEntityOrDefaultWithETagAsync(partitionKey, rowKey, cancellationToken);

        public (T? Entity, ETag ETag) GetEntityOrDefaultWithETag(
            string partitionKey,
            string rowKey)
            => blobSet.GetEntityOrDefaultWithETag(partitionKey, rowKey);

        public IAsyncEnumerable<(T Entity, ETag ETag)> QueryWithETagAsync(
            Expression<Func<T, bool>>? filter,
            int? limit,
            CancellationToken cancellationToken = default)
            => blobSet.QueryWithETagAsync(filter, limit, cancellationToken);

        public IEnumerable<(T Entity, ETag ETag)> QueryWithETag(
            Expression<Func<T, bool>>? filter,
            int? limit)
            => blobSet.QueryWithETag(filter, limit);
    }
}
