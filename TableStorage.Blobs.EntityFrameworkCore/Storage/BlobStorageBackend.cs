using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Update;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.Blobs.EntityFrameworkCore.Storage;

public sealed class BlobStorageBackend(BlobStorageClientProvider clientProvider) : IStorageBackend
{
    private const string ETagPropertyName = nameof(ETag);

    public string StorageKind => TableStorageAnnotationNames.BlobKind;

    public bool CanHandle(IReadOnlyEntityType entityType)
        => BlobStorageEntityTypeValidator.Instance.CanHandle(entityType);

    public void ValidateEntityType(IEntityType entityType, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
        => BlobStorageEntityTypeValidator.Instance.ValidateEntityType(entityType, logger);

    public bool? CanConnect()
    {
        BlobServiceClient? client = clientProvider.ServiceClient;
        if (client is null)
        {
            return null;
        }

        try
        {
            _ = client.GetAccountInfo();
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    public async Task<bool?> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        BlobServiceClient? client = clientProvider.ServiceClient;
        if (client is null)
        {
            return null;
        }

        try
        {
            _ = await client.GetAccountInfoAsync(cancellationToken);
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

        List<string> containerNames = GetDistinctContainerNames(model);
        if (containerNames.Count == 0)
        {
            return false;
        }

        BlobServiceClient client = clientProvider.GetRequiredServiceClient();
        bool created = false;

        foreach (string containerName in containerNames)
        {
            try
            {
                _ = client.CreateBlobContainer(containerName);
                created = true;
            }
            catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode == BlobErrorCode.ContainerAlreadyExists)
            {
                // Container already exists.
            }
        }

        return created;
    }

    public async Task<bool> EnsureCreatedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> containerNames = GetDistinctContainerNames(model);
        if (containerNames.Count == 0)
        {
            return false;
        }

        BlobServiceClient client = clientProvider.GetRequiredServiceClient();
        bool created = false;

        foreach (string containerName in containerNames)
        {
            try
            {
                _ = await client.CreateBlobContainerAsync(containerName, cancellationToken: cancellationToken);
                created = true;
            }
            catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode == BlobErrorCode.ContainerAlreadyExists)
            {
                // Container already exists.
            }
        }

        return created;
    }

    public bool EnsureDeleted(IReadOnlyModel model)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> containerNames = GetDistinctContainerNames(model);
        if (containerNames.Count == 0)
        {
            return false;
        }

        BlobServiceClient client = clientProvider.GetRequiredServiceClient();
        bool deleted = false;

        foreach (string containerName in containerNames)
        {
            try
            {
                Response response = client.DeleteBlobContainer(containerName);
                if (response.Status != 404)
                {
                    deleted = true;
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Container did not exist.
            }
        }

        return deleted;
    }

    public async Task<bool> EnsureDeletedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(model);

        List<string> containerNames = GetDistinctContainerNames(model);
        if (containerNames.Count == 0)
        {
            return false;
        }

        BlobServiceClient client = clientProvider.GetRequiredServiceClient();
        bool deleted = false;

        foreach (string containerName in containerNames)
        {
            try
            {
                Response response = await client.DeleteBlobContainerAsync(containerName, cancellationToken: cancellationToken);
                if (response.Status != 404)
                {
                    deleted = true;
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Container did not exist.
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

        foreach (IUpdateEntry entry in entries)
        {
            IEntityType entityType = entry.EntityType;
            IProperty? etagProperty = FindETagProperty(entityType);
            bool isTph = entityType.IsTphHierarchy();

            try
            {
                if (isTph)
                {
                    affected += SaveTphEntrySync(entry, entityType, etagProperty);
                    continue;
                }

                IBlobSetAccessor accessor = clientProvider.GetBlobSetAccessor(entityType);

                switch (entry.EntityState)
                {
                    case EntityState.Added:
                        {
                            object entity = entry.ToEntityEntry().Entity;
                            ETag newETag = accessor.AddEntityWithETag(entity);
                            ApplyPostSave(entry, entity, etagProperty, newETag);
                            affected++;
                            break;
                        }

                    case EntityState.Modified:
                        {
                            ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                            object entity = entry.ToEntityEntry().Entity;
                            ETag newETag = accessor.UpdateEntityWithETag(entity, ifMatch);
                            ApplyPostSave(entry, entity, etagProperty, newETag);
                            affected++;
                            break;
                        }

                    case EntityState.Deleted:
                        {
                            ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                            (string partitionKey, string rowKey) = GetPartitionAndRowKeys(entry);
                            accessor.DeleteEntityWithETag(partitionKey, rowKey, ifMatch);
                            affected++;
                            break;
                        }

                    default:
                        break;
                }
            }
            catch (RequestFailedException ex)
            {
                throw MapRequestException(ex, entry);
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

        foreach (IUpdateEntry entry in entries)
        {
            IEntityType entityType = entry.EntityType;
            IProperty? etagProperty = FindETagProperty(entityType);
            bool isTph = entityType.IsTphHierarchy();

            try
            {
                if (isTph)
                {
                    affected += await SaveTphEntryAsync(entry, entityType, etagProperty, cancellationToken);
                    continue;
                }

                IBlobSetAccessor accessor = clientProvider.GetBlobSetAccessor(entityType);

                switch (entry.EntityState)
                {
                    case EntityState.Added:
                        {
                            object entity = entry.ToEntityEntry().Entity;
                            ETag newETag = await accessor.AddEntityWithETagAsync(entity, cancellationToken);
                            ApplyPostSave(entry, entity, etagProperty, newETag);
                            affected++;
                            break;
                        }

                    case EntityState.Modified:
                        {
                            ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                            object entity = entry.ToEntityEntry().Entity;
                            ETag newETag = await accessor.UpdateEntityWithETagAsync(entity, ifMatch, cancellationToken);
                            ApplyPostSave(entry, entity, etagProperty, newETag);
                            affected++;
                            break;
                        }

                    case EntityState.Deleted:
                        {
                            ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                            (string partitionKey, string rowKey) = GetPartitionAndRowKeys(entry);
                            await accessor.DeleteEntityWithETagAsync(partitionKey, rowKey, ifMatch, cancellationToken);
                            affected++;
                            break;
                        }

                    default:
                        break;
                }
            }
            catch (RequestFailedException ex)
            {
                throw MapRequestException(ex, entry);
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

        if (entityType.IsTphHierarchy())
        {
            return await ExecuteTphPointReadAsync<TEntity>(entityType, partitionKey, rowKey, cancellationToken);
        }

        IBlobSetQueryAccessor<TEntity> accessor = (IBlobSetQueryAccessor<TEntity>)clientProvider.GetBlobSetAccessor(entityType);
        (TEntity? entity, ETag etag) = await accessor.GetEntityOrDefaultWithETagAsync(partitionKey, rowKey, cancellationToken);
        if (entity is not null)
        {
            HydrateETag(entityType, entity, etag);
        }

        return entity;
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

        if (entityType.IsTphHierarchy())
        {
            return ExecuteTphPointRead<TEntity>(entityType, partitionKey, rowKey);
        }

        IBlobSetQueryAccessor<TEntity> accessor = (IBlobSetQueryAccessor<TEntity>)clientProvider.GetBlobSetAccessor(entityType);
        (TEntity? entity, ETag etag) = accessor.GetEntityOrDefaultWithETag(partitionKey, rowKey);
        if (entity is not null)
        {
            HydrateETag(entityType, entity, etag);
        }

        return entity;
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

        if (entityType.IsTphHierarchy())
        {
            await foreach (TEntity entity in ExecuteTphQueryAsync(entityType, filter, limit, cancellationToken))
            {
                yield return entity;
            }

            yield break;
        }

        IBlobSetQueryAccessor<TEntity> accessor = (IBlobSetQueryAccessor<TEntity>)clientProvider.GetBlobSetAccessor(entityType);
        await foreach ((TEntity entity, ETag etag) in accessor.QueryWithETagAsync(filter, limit, cancellationToken))
        {
            HydrateETag(entityType, entity, etag);
            yield return entity;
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

        if (entityType.IsTphHierarchy())
        {
            foreach (TEntity entity in ExecuteTphQuery(entityType, filter, limit))
            {
                yield return entity;
            }

            yield break;
        }

        IBlobSetQueryAccessor<TEntity> accessor = (IBlobSetQueryAccessor<TEntity>)clientProvider.GetBlobSetAccessor(entityType);
        foreach ((TEntity entity, ETag etag) in accessor.QueryWithETag(filter, limit))
        {
            HydrateETag(entityType, entity, etag);
            yield return entity;
        }
    }

    private static void HydrateETag<TEntity>(IReadOnlyEntityType entityType, TEntity entity, ETag etag)
        where TEntity : class
    {
        if (etag != default)
        {
            if (entity is ITableEntity tableEntity)
            {
                tableEntity.ETag = etag;
            }
            else
            {
                IReadOnlyProperty? etagProperty = entityType.FindProperty(ETagPropertyName);
                if (etagProperty is not null
                    && etagProperty.ClrType == typeof(ETag)
                    && etagProperty.PropertyInfo is { CanWrite: true } clrProperty)
                {
                    clrProperty.SetValue(entity, etag);
                }
            }
        }

        if (entity is IChangeTracking trackedEntity)
        {
            trackedEntity.AcceptChanges();
        }
    }

    private List<string> GetDistinctContainerNames(IReadOnlyModel model)
    {
        HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
        List<string> containerNames = [];

        foreach (IReadOnlyEntityType entityType in model.GetEntityTypes())
        {
            if (!CanHandle(entityType))
            {
                continue;
            }

            string containerName = entityType.GetBlobContainerName();
            if (seen.Add(containerName))
            {
                containerNames.Add(containerName);
            }
        }

        return containerNames;
    }

    private static IProperty? FindETagProperty(IEntityType entityType)
    {
        IProperty? etagProperty = entityType.FindProperty(ETagPropertyName);
        return etagProperty is not null && etagProperty.ClrType == typeof(ETag)
            ? etagProperty
            : null;
    }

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

        return ETag.All;
    }

    private static (string PartitionKey, string RowKey) GetPartitionAndRowKeys(IUpdateEntry entry)
    {
        if (entry.ToEntityEntry().Entity is IBlobEntity blobEntity)
        {
            return (blobEntity.PartitionKey, blobEntity.RowKey);
        }

        IEntityType entityType = entry.EntityType;
        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();

        IProperty pkProperty = entityType.FindProperty(pkPropName)
            ?? throw new InvalidOperationException($"Partition key property '{pkPropName}' was not found on entity type '{entityType.DisplayName()}'.");
        IProperty rkProperty = entityType.FindProperty(rkPropName)
            ?? throw new InvalidOperationException($"Row key property '{rkPropName}' was not found on entity type '{entityType.DisplayName()}'.");

        string pk = entry.GetCurrentValue(pkProperty) as string
            ?? throw new InvalidOperationException($"Partition key property '{pkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");
        string rk = entry.GetCurrentValue(rkProperty) as string
            ?? throw new InvalidOperationException($"Row key property '{rkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");

        return (pk, rk);
    }

    private static void ApplyPostSave(IUpdateEntry entry, object entity, IProperty? etagProperty, ETag newETag)
    {
        if (etagProperty is not null && newETag != default)
        {
            entry.SetStoreGeneratedValue(etagProperty, newETag);
        }

        if (entity is IChangeTracking trackedEntity)
        {
            trackedEntity.AcceptChanges();
        }
    }

    private static DbUpdateException MapRequestException(RequestFailedException ex, IUpdateEntry entry)
    {
        if (ex.Status == 412
            || (ex.Status == 404
                && ex.ErrorCode != BlobErrorCode.ContainerNotFound
                && entry.EntityState is EntityState.Modified or EntityState.Deleted))
        {
            return new DbUpdateConcurrencyException(ex.Message, ex, [entry]);
        }

        return new DbUpdateException(ex.Message, ex, [entry]);
    }

    private readonly struct TphBlobInfo(
        string containerName,
        bool isAppendBlob,
        TableDiscriminatorMode? discriminatorMode,
        string discriminatorTagKey,
        Dictionary<string, IReadOnlyEntityType> concreteByDiscriminator)
    {
        public string ContainerName { get; } = containerName;
        public bool IsAppendBlob { get; } = isAppendBlob;
        public TableDiscriminatorMode? DiscriminatorMode { get; } = discriminatorMode;
        public string DiscriminatorTagKey { get; } = discriminatorTagKey;
        public Dictionary<string, IReadOnlyEntityType> ConcreteByDiscriminator { get; } = concreteByDiscriminator;
    }

    private static TphBlobInfo ResolveTphInfo(IReadOnlyEntityType queryEntityType)
    {
        IReadOnlyEntityType rootType = queryEntityType.GetRootType();
        string containerName = queryEntityType.GetBlobContainerName();
        bool isAppendBlob = string.Equals(queryEntityType.GetStorageKind(), TableStorageAnnotationNames.AppendBlobKind, StringComparison.Ordinal);

        IReadOnlyProperty? discriminatorProperty = rootType.FindDiscriminatorProperty();
        string pkPropName = rootType.GetPartitionKeyPropertyName();
        string rkPropName = rootType.GetRowKeyPropertyName();

        TableDiscriminatorMode? mode;
        string tagKey;

        if (discriminatorProperty is null
            || string.Equals(discriminatorProperty.Name, TableStorageAnnotationNames.DefaultDiscriminatorPropertyName, StringComparison.Ordinal))
        {
            mode = TableDiscriminatorMode.DollarType;
            tagKey = "type";
        }
        else if (string.Equals(discriminatorProperty.Name, pkPropName, StringComparison.Ordinal)
            || string.Equals(discriminatorProperty.Name, nameof(IBlobEntity.PartitionKey), StringComparison.Ordinal))
        {
            mode = TableDiscriminatorMode.PartitionKey;
            tagKey = "partition";
        }
        else if (string.Equals(discriminatorProperty.Name, rkPropName, StringComparison.Ordinal)
            || string.Equals(discriminatorProperty.Name, nameof(IBlobEntity.RowKey), StringComparison.Ordinal))
        {
            mode = TableDiscriminatorMode.RowKey;
            tagKey = "row";
        }
        else
        {
            mode = null;
            tagKey = discriminatorProperty.Name;
        }

        Dictionary<string, IReadOnlyEntityType> concreteByDiscriminator = [with(StringComparer.Ordinal)];
        foreach (IReadOnlyEntityType candidate in queryEntityType.GetDerivedTypesInclusive())
        {
            if (candidate.ClrType.IsAbstract)
            {
                continue;
            }

            string discValue = GetDiscriminatorStringValue(candidate);
            concreteByDiscriminator[discValue] = candidate;
        }

        return new TphBlobInfo(containerName, isAppendBlob, mode, tagKey, concreteByDiscriminator);
    }

    private static string GetDiscriminatorStringValue(IReadOnlyEntityType concreteEntityType)
    {
        object? rawValue = concreteEntityType.GetDiscriminatorValue();
        return rawValue is not null
            ? Convert.ToString(rawValue, CultureInfo.InvariantCulture) ?? concreteEntityType.ClrType.Name
            : concreteEntityType.ClrType.Name;
    }

    private int SaveTphEntrySync(IUpdateEntry entry, IEntityType entityType, IProperty? etagProperty)
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        BlobContainerClient container = clientProvider.GetContainerClientSync(info.ContainerName);

        switch (entry.EntityState)
        {
            case EntityState.Added:
                {
                    object entity = entry.ToEntityEntry().Entity;
                    ETag newETag = UploadTphBlobSync(container, entry, entityType, entity, info, new BlobRequestConditions { IfNoneMatch = ETag.All });
                    ApplyPostSave(entry, entity, etagProperty, newETag);
                    return 1;
                }

            case EntityState.Modified:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    object entity = entry.ToEntityEntry().Entity;
                    ETag newETag = UploadTphBlobSync(container, entry, entityType, entity, info, new BlobRequestConditions { IfMatch = ifMatch });
                    ApplyPostSave(entry, entity, etagProperty, newETag);
                    return 1;
                }

            case EntityState.Deleted:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    (string pk, string rk) = ResolveTphEntryKeys(entry, entityType, info);
                    BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, BlobId.Get(pk, rk));
                    _ = blob.Delete(conditions: new BlobRequestConditions { IfMatch = ifMatch });
                    return 1;
                }

            default:
                return 0;
        }
    }

    private async Task<int> SaveTphEntryAsync(IUpdateEntry entry, IEntityType entityType, IProperty? etagProperty, CancellationToken cancellationToken)
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        BlobContainerClient container = await clientProvider.GetContainerClientAsync(info.ContainerName);

        switch (entry.EntityState)
        {
            case EntityState.Added:
                {
                    object entity = entry.ToEntityEntry().Entity;
                    ETag newETag = await UploadTphBlobAsync(container, entry, entityType, entity, info, new BlobRequestConditions { IfNoneMatch = ETag.All }, cancellationToken);
                    ApplyPostSave(entry, entity, etagProperty, newETag);
                    return 1;
                }

            case EntityState.Modified:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    object entity = entry.ToEntityEntry().Entity;
                    ETag newETag = await UploadTphBlobAsync(container, entry, entityType, entity, info, new BlobRequestConditions { IfMatch = ifMatch }, cancellationToken);
                    ApplyPostSave(entry, entity, etagProperty, newETag);
                    return 1;
                }

            case EntityState.Deleted:
                {
                    ETag ifMatch = GetIfMatchETag(entry, etagProperty);
                    (string pk, string rk) = ResolveTphEntryKeys(entry, entityType, info);
                    BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, BlobId.Get(pk, rk));
                    _ = await blob.DeleteAsync(conditions: new BlobRequestConditions { IfMatch = ifMatch }, cancellationToken: cancellationToken);
                    return 1;
                }

            default:
                return 0;
        }
    }

    private static (string PartitionKey, string RowKey) ResolveTphEntryKeys(IUpdateEntry entry, IEntityType entityType, in TphBlobInfo info)
    {
        (string pk, string rk) = GetPartitionAndRowKeys(entry);
        if (info.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            pk = GetDiscriminatorStringValue(entityType);
        }
        else if (info.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            rk = GetDiscriminatorStringValue(entityType);
        }

        return (pk, rk);
    }

    private BinaryData PrepareTphUpload(
        IUpdateEntry entry,
        IEntityType entityType,
        object entity,
        in TphBlobInfo info,
        out string blobId,
        out Dictionary<string, string> metadata,
        out Dictionary<string, string>? tags)
    {
        (string pk, string rk) = ResolveTphEntryKeys(entry, entityType, info);
        blobId = BlobId.Get(pk, rk);

        string discValue = GetDiscriminatorStringValue(entityType);
        ConcreteBlobSerializer concreteSerializer = BlobStorageClientProvider.GetConcreteSerializer(entityType.ClrType);
        BinaryData data = concreteSerializer.Serialize(clientProvider.BlobOptions.Serializer, info.ContainerName, entity);

        metadata = new Dictionary<string, string>(1)
        {
            [info.DiscriminatorTagKey] = discValue
        };

        if (clientProvider.BlobOptions.UseTags)
        {
            IReadOnlyCollection<string> tagNames = entityType.GetBlobTagPropertyNames();
            tags = new Dictionary<string, string>(3 + tagNames.Count)
            {
                ["partition"] = pk,
                ["row"] = rk
            };

            if (info.DiscriminatorMode is not (TableDiscriminatorMode.PartitionKey or TableDiscriminatorMode.RowKey))
            {
                tags[info.DiscriminatorTagKey] = discValue;
            }

            if (entity is IBlobEntity blobEntity)
            {
                foreach (string tagName in tagNames)
                {
                    object? tagValue = blobEntity[tagName];
                    if (tagValue is not null)
                    {
                        tags[tagName] = tagValue.ToString()!;
                    }
                }
            }
        }
        else
        {
            tags = null;
        }

        return data;
    }

    private async Task<ETag> UploadTphBlobAsync(
        BlobContainerClient container,
        IUpdateEntry entry,
        IEntityType entityType,
        object entity,
        TphBlobInfo info,
        BlobRequestConditions conditions,
        CancellationToken cancellationToken)
    {
        BinaryData data = PrepareTphUpload(entry, entityType, entity, info, out string blobId, out Dictionary<string, string> metadata, out Dictionary<string, string>? tags);

        if (info.IsAppendBlob)
        {
            AppendBlobClient appendBlob = container.GetAppendBlobClient(blobId);
            AppendBlobCreateOptions createOptions = new()
            {
                Conditions = new AppendBlobRequestConditions
                {
                    IfMatch = conditions.IfMatch,
                    IfNoneMatch = conditions.IfNoneMatch
                },
                Metadata = metadata,
                Tags = tags
            };

            Response<BlobContentInfo> createResponse = await appendBlob.CreateAsync(createOptions, cancellationToken);
            await using Stream stream = data.ToStream();
            if (stream.Length == 0)
            {
                return createResponse.Value.ETag;
            }

            ETag? appendETag = await AppendBlocksAsync(appendBlob, stream, createResponse.Value.ETag, cancellationToken);
            return appendETag ?? createResponse.Value.ETag;
        }

        BlobClient blob = container.GetBlobClient(blobId);
        BlobUploadOptions uploadOptions = new()
        {
            Conditions = conditions,
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> response = await blob.UploadAsync(data, uploadOptions, cancellationToken);
        return response.Value.ETag;
    }

    private ETag UploadTphBlobSync(
        BlobContainerClient container,
        IUpdateEntry entry,
        IEntityType entityType,
        object entity,
        in TphBlobInfo info,
        BlobRequestConditions conditions)
    {
        BinaryData data = PrepareTphUpload(entry, entityType, entity, info, out string blobId, out Dictionary<string, string> metadata, out Dictionary<string, string>? tags);

        if (info.IsAppendBlob)
        {
            AppendBlobClient appendBlob = container.GetAppendBlobClient(blobId);
            AppendBlobCreateOptions createOptions = new()
            {
                Conditions = new AppendBlobRequestConditions
                {
                    IfMatch = conditions.IfMatch,
                    IfNoneMatch = conditions.IfNoneMatch
                },
                Metadata = metadata,
                Tags = tags
            };

            Response<BlobContentInfo> createResponse = appendBlob.Create(createOptions);
            using Stream stream = data.ToStream();
            if (stream.Length == 0)
            {
                return createResponse.Value.ETag;
            }

            ETag? appendETag = AppendBlocksSync(appendBlob, stream, createResponse.Value.ETag);
            return appendETag ?? createResponse.Value.ETag;
        }

        BlobClient blob = container.GetBlobClient(blobId);
        BlobUploadOptions uploadOptions = new()
        {
            Conditions = conditions,
            Metadata = metadata,
            Tags = tags
        };

        Response<BlobContentInfo> response = blob.Upload(data, uploadOptions);
        return response.Value.ETag;
    }

    private static async Task<ETag?> AppendBlocksAsync(AppendBlobClient client, Stream stream, ETag initialETag, CancellationToken cancellationToken)
    {
        ETag currentETag = initialETag;
        int maxBlockSize = client.AppendBlobMaxAppendBlockBytes;
        if (maxBlockSize > stream.Length)
        {
            Response<BlobAppendInfo> response = await client.AppendBlockAsync(
                stream,
                conditions: new AppendBlobRequestConditions { IfMatch = currentETag },
                cancellationToken: cancellationToken);
            return response.Value.ETag;
        }

        ETag? etag = null;
        byte[] buffer = new byte[maxBlockSize];
        int bytesRead;
        while ((bytesRead = await stream.ReadAsync(buffer.AsMemory(0, maxBlockSize), cancellationToken)) > 0)
        {
            await using Stream chunk = BinaryData.FromBytes(buffer.AsMemory(0, bytesRead)).ToStream();
            Response<BlobAppendInfo> response = await client.AppendBlockAsync(
                chunk,
                conditions: new AppendBlobRequestConditions { IfMatch = currentETag },
                cancellationToken: cancellationToken);
            etag = response.Value.ETag;
            currentETag = response.Value.ETag;
        }

        return etag;
    }

    private static ETag? AppendBlocksSync(AppendBlobClient client, Stream stream, ETag initialETag)
    {
        ETag currentETag = initialETag;
        int maxBlockSize = client.AppendBlobMaxAppendBlockBytes;
        if (maxBlockSize > stream.Length)
        {
            Response<BlobAppendInfo> response = client.AppendBlock(
                stream,
                conditions: new AppendBlobRequestConditions { IfMatch = currentETag });
            return response.Value.ETag;
        }

        ETag? etag = null;
        byte[] buffer = new byte[maxBlockSize];
        int bytesRead;
        while ((bytesRead = stream.Read(buffer, 0, maxBlockSize)) > 0)
        {
            using Stream chunk = BinaryData.FromBytes(buffer.AsMemory(0, bytesRead)).ToStream();
            Response<BlobAppendInfo> response = client.AppendBlock(
                chunk,
                conditions: new AppendBlobRequestConditions { IfMatch = currentETag });
            etag = response.Value.ETag;
            currentETag = response.Value.ETag;
        }

        return etag;
    }

    private async Task<TEntity?> ExecuteTphPointReadAsync<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        if (info.ConcreteByDiscriminator.Count == 0)
        {
            return null;
        }

        BlobContainerClient container = await clientProvider.GetContainerClientAsync(info.ContainerName);
        BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, BlobId.Get(partitionKey, rowKey));
        return await DownloadAndMaterializeTphAsync<TEntity>(blob, info, cancellationToken);
    }

    private TEntity? ExecuteTphPointRead<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey)
        where TEntity : class
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        if (info.ConcreteByDiscriminator.Count == 0)
        {
            return null;
        }

        BlobContainerClient container = clientProvider.GetContainerClientSync(info.ContainerName);
        BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, BlobId.Get(partitionKey, rowKey));
        return DownloadAndMaterializeTphSync<TEntity>(blob, info);
    }

    private async IAsyncEnumerable<TEntity> ExecuteTphQueryAsync<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        [EnumeratorCancellation] CancellationToken cancellationToken)
        where TEntity : class
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        if (info.ConcreteByDiscriminator.Count == 0)
        {
            yield break;
        }

        Func<TEntity, bool>? compiledFilter = filter?.Compile();
        BlobContainerClient container = await clientProvider.GetContainerClientAsync(info.ContainerName);
        int yielded = 0;

        await foreach (string blobName in EnumerateTphCandidateBlobNamesAsync(container, entityType, info, cancellationToken))
        {
            BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, blobName);
            TEntity? materialized = await DownloadAndMaterializeTphAsync<TEntity>(blob, info, cancellationToken);
            if (materialized is null || (compiledFilter is not null && !compiledFilter(materialized)))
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

    private IEnumerable<TEntity> ExecuteTphQuery<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit)
        where TEntity : class
    {
        TphBlobInfo info = ResolveTphInfo(entityType);
        if (info.ConcreteByDiscriminator.Count == 0)
        {
            yield break;
        }

        Func<TEntity, bool>? compiledFilter = filter?.Compile();
        BlobContainerClient container = clientProvider.GetContainerClientSync(info.ContainerName);
        int yielded = 0;

        foreach (string blobName in EnumerateTphCandidateBlobNamesSync(container, entityType, info))
        {
            BlobBaseClient blob = GetBlobBaseClient(container, info.IsAppendBlob, blobName);
            TEntity? materialized = DownloadAndMaterializeTphSync<TEntity>(blob, info);
            if (materialized is null || (compiledFilter is not null && !compiledFilter(materialized)))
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

    private async IAsyncEnumerable<string> EnumerateTphCandidateBlobNamesAsync(
        BlobContainerClient container,
        IReadOnlyEntityType entityType,
        TphBlobInfo info,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        bool useTags = clientProvider.BlobOptions.UseTags;

        if (useTags && entityType.BaseType is not null)
        {
            foreach (string discValue in info.ConcreteByDiscriminator.Keys)
            {
                string tagFilter = PolymorphicBlobHelpers.FormatTagEquality(info.DiscriminatorTagKey, discValue);
                await foreach (TaggedBlobItem taggedBlob in container.FindBlobsByTagsAsync(tagFilter, cancellationToken))
                {
                    yield return taggedBlob.BlobName;
                }
            }

            yield break;
        }

        if (!useTags && info.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            foreach (string discValue in info.ConcreteByDiscriminator.Keys)
            {
                await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: discValue + "/", cancellationToken: cancellationToken))
                {
                    yield return blob.Name;
                }
            }

            yield break;
        }

        BlobTraits traits = GetTphListingTraits(info, useTags);

        await foreach (BlobItem blob in container.GetBlobsAsync(traits, BlobStates.None, cancellationToken: cancellationToken))
        {
            if (MatchesTphBlobItem(blob, info, useTags))
            {
                yield return blob.Name;
            }
        }
    }

    private IEnumerable<string> EnumerateTphCandidateBlobNamesSync(
        BlobContainerClient container,
        IReadOnlyEntityType entityType,
        TphBlobInfo info)
    {
        bool useTags = clientProvider.BlobOptions.UseTags;

        if (useTags && entityType.BaseType is not null)
        {
            foreach (string discValue in info.ConcreteByDiscriminator.Keys)
            {
                string tagFilter = PolymorphicBlobHelpers.FormatTagEquality(info.DiscriminatorTagKey, discValue);
                foreach (TaggedBlobItem taggedBlob in container.FindBlobsByTags(tagFilter))
                {
                    yield return taggedBlob.BlobName;
                }
            }

            yield break;
        }

        if (!useTags && info.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            foreach (string discValue in info.ConcreteByDiscriminator.Keys)
            {
                foreach (BlobItem blob in container.GetBlobs(BlobTraits.None, BlobStates.None, prefix: discValue + "/"))
                {
                    yield return blob.Name;
                }
            }

            yield break;
        }

        BlobTraits traits = GetTphListingTraits(info, useTags);

        foreach (BlobItem blob in container.GetBlobs(traits, BlobStates.None))
        {
            if (MatchesTphBlobItem(blob, info, useTags))
            {
                yield return blob.Name;
            }
        }
    }

    private static BlobTraits GetTphListingTraits(in TphBlobInfo info, bool useTags)
    {
        if (useTags)
        {
            return BlobTraits.Tags;
        }

        return info.DiscriminatorMode is TableDiscriminatorMode.PartitionKey or TableDiscriminatorMode.RowKey
            ? BlobTraits.None
            : BlobTraits.Metadata;
    }

    private static bool MatchesTphBlobItem(BlobItem blob, in TphBlobInfo info, bool useTags)
    {
        if (info.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            return info.ConcreteByDiscriminator.ContainsKey(BlobId.Parse(blob.Name).PartitionKey);
        }

        if (info.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            return info.ConcreteByDiscriminator.ContainsKey(BlobId.Parse(blob.Name).RowKey);
        }

        if (useTags && blob.Tags is not null && blob.Tags.TryGetValue(info.DiscriminatorTagKey, out string? tagValue))
        {
            return info.ConcreteByDiscriminator.ContainsKey(tagValue);
        }

        if (PolymorphicBlobHelpers.TryGetMetadataValue(blob.Metadata, info.DiscriminatorTagKey, out string? metaValue) && metaValue is not null)
        {
            return info.ConcreteByDiscriminator.ContainsKey(metaValue);
        }

        // If listing didn't include tags/metadata (e.g., tags disabled with metadata omitted), fall back to download-time check.
        return !useTags && (blob.Metadata is null || blob.Metadata.Count == 0);
    }

    private async Task<TEntity?> DownloadAndMaterializeTphAsync<TEntity>(
        BlobBaseClient blob,
        TphBlobInfo info,
        CancellationToken cancellationToken)
        where TEntity : class
    {
        Response<BlobDownloadResult> response;
        try
        {
            response = await blob.DownloadContentAsync(cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }

        BinaryData content = response.Value.Content;
        if (content.ToMemory().Length == 0)
        {
            return null;
        }

        string? discValue = ExtractTphDiscriminator(blob.Name, response.Value.Details.Metadata, info);
        if (discValue is null || !info.ConcreteByDiscriminator.TryGetValue(discValue, out IReadOnlyEntityType? concreteEntityType))
        {
            return null;
        }

        ConcreteBlobSerializer concreteSerializer = BlobStorageClientProvider.GetConcreteSerializer(concreteEntityType.ClrType);
        await using Stream stream = content.ToStream();
        object? rawEntity = await concreteSerializer.DeserializeAsync(clientProvider.BlobOptions.Serializer, info.ContainerName, stream, cancellationToken);
        if (rawEntity is not TEntity typedEntity)
        {
            return null;
        }

        HydrateETag(concreteEntityType, typedEntity, response.Value.Details.ETag);
        return typedEntity;
    }

    private TEntity? DownloadAndMaterializeTphSync<TEntity>(
        BlobBaseClient blob,
        in TphBlobInfo info)
        where TEntity : class
    {
        Response<BlobDownloadResult> response;
        try
        {
            response = blob.DownloadContent();
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }

        BinaryData content = response.Value.Content;
        if (content.ToMemory().Length == 0)
        {
            return null;
        }

        string? discValue = ExtractTphDiscriminator(blob.Name, response.Value.Details.Metadata, info);
        if (discValue is null || !info.ConcreteByDiscriminator.TryGetValue(discValue, out IReadOnlyEntityType? concreteEntityType))
        {
            return null;
        }

        ConcreteBlobSerializer concreteSerializer = BlobStorageClientProvider.GetConcreteSerializer(concreteEntityType.ClrType);
        object? rawEntity = concreteSerializer.DeserializeSync(clientProvider.BlobOptions.Serializer, info.ContainerName, content);
        if (rawEntity is not TEntity typedEntity)
        {
            return null;
        }

        HydrateETag(concreteEntityType, typedEntity, response.Value.Details.ETag);
        return typedEntity;
    }

    private static string? ExtractTphDiscriminator(string blobName, IDictionary<string, string>? metadata, in TphBlobInfo info)
    {
        if (info.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            return BlobId.Parse(blobName).PartitionKey;
        }

        if (info.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            return BlobId.Parse(blobName).RowKey;
        }

        return PolymorphicBlobHelpers.TryGetMetadataValue(metadata, info.DiscriminatorTagKey, out string? value)
            ? value
            : null;
    }

    private static BlobBaseClient GetBlobBaseClient(BlobContainerClient container, bool isAppendBlob, string blobName)
        => isAppendBlob
            ? container.GetAppendBlobClient(blobName)
            : container.GetBlobClient(blobName);
}
