using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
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
            IBlobSetAccessor accessor = clientProvider.GetBlobSetAccessor(entityType);
            IProperty? etagProperty = FindETagProperty(entityType);

            try
            {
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
            IBlobSetAccessor accessor = clientProvider.GetBlobSetAccessor(entityType);
            IProperty? etagProperty = FindETagProperty(entityType);

            try
            {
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
}
