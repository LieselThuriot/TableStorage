using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using TableStorage.EntityFrameworkCore.Migrations.Internal;
using TableStorage.EntityFrameworkCore.Migrations.Operations;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Executes Azure Table Storage migration operations.
/// </summary>
public sealed class TableStorageMigrationOperationExecutor : IStorageMigrationOperationExecutor
{
    private const int MaxAzureTransactionBatchSize = 100;
    private const string ODataETagPropertyName = "odata.etag";

    private readonly TableStorageClientProvider _clientProvider;

    public TableStorageMigrationOperationExecutor(TableStorageClientProvider clientProvider)
    {
        ArgumentNullException.ThrowIfNull(clientProvider);

        _clientProvider = clientProvider;
    }

    public bool CanExecute(StorageMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        return operation is CreateTableOperation
            or DeleteTableOperation
            or CopyTableOperation
            or RenameTableOperation
            or AddEntityPropertyOperation
            or RenameEntityPropertyOperation
            or RemoveEntityPropertyOperation
            or TransformEntitiesOperation
            or SeedEntitiesOperation;
    }

    public Task ExecuteAsync(StorageMigrationOperation operation, StorageMigrationContext context, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(context);

        TableServiceClient serviceClient = _clientProvider.GetRequiredServiceClient();
        int chunkSize = GetTransactionChunkSize();

        return operation switch
        {
            CreateTableOperation createTable => CreateTableAsync(serviceClient, createTable.TableName, cancellationToken),
            DeleteTableOperation deleteTable => DeleteTableAsync(serviceClient, deleteTable.TableName, cancellationToken),
            CopyTableOperation copyTable => CopyTableAsync(serviceClient, copyTable.SourceTableName, copyTable.TargetTableName, copyTable.Overwrite, chunkSize, cancellationToken),
            RenameTableOperation renameTable => ExecuteRenameTableAsync(serviceClient, renameTable, chunkSize, cancellationToken),
            AddEntityPropertyOperation addProperty => UpdateEntitiesAsync(serviceClient, addProperty.TableName, addProperty.Filter, entity => BuildAddPropertyAction(entity, addProperty), chunkSize, cancellationToken),
            RenameEntityPropertyOperation renameProperty => UpdateEntitiesAsync(serviceClient, renameProperty.TableName, renameProperty.Filter, entity => BuildRenamePropertyAction(entity, renameProperty), chunkSize, cancellationToken),
            RemoveEntityPropertyOperation removeProperty => UpdateEntitiesAsync(serviceClient, removeProperty.TableName, removeProperty.Filter, entity => BuildRemovePropertyAction(entity, removeProperty), chunkSize, cancellationToken),
            TransformEntitiesOperation transformEntities => UpdateEntitiesAsync(serviceClient, transformEntities.TableName, transformEntities.Filter, entity => BuildTransformAction(entity, transformEntities), chunkSize, cancellationToken),
            SeedEntitiesOperation seedEntities => ExecuteSeedEntitiesAsync(serviceClient, seedEntities, chunkSize, cancellationToken),
            _ => throw new NotSupportedException($"The migration operation '{operation.GetType().Name}' is not supported by '{nameof(TableStorageMigrationOperationExecutor)}'.")
        };
    }

    private int GetTransactionChunkSize()
        => Math.Clamp(_clientProvider.TableOptions.TransactionChunkSize, 1, MaxAzureTransactionBatchSize);

    private static async Task CreateTableAsync(TableServiceClient serviceClient, string tableName, CancellationToken cancellationToken)
    {
        try
        {
            _ = await serviceClient.CreateTableAsync(tableName, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode != TableErrorCode.TableBeingDeleted)
        {
            // Table already exists.
        }
    }

    private static async Task DeleteTableAsync(TableServiceClient serviceClient, string tableName, CancellationToken cancellationToken)
    {
        try
        {
            _ = await serviceClient.DeleteTableAsync(tableName, cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            // Table did not exist.
        }
    }

    private static async Task CopyTableAsync(
        TableServiceClient serviceClient,
        string sourceTableName,
        string targetTableName,
        bool overwrite,
        int chunkSize,
        CancellationToken cancellationToken)
    {
        await CreateTableAsync(serviceClient, targetTableName, cancellationToken);

        TableClient sourceClient = serviceClient.GetTableClient(sourceTableName);
        TableClient targetClient = serviceClient.GetTableClient(targetTableName);
        TableTransactionActionType actionType = overwrite ? TableTransactionActionType.UpsertReplace : TableTransactionActionType.Add;
        PartitionBatcher batcher = new(targetClient, chunkSize);

        await foreach (TableEntity entity in sourceClient.QueryAsync<TableEntity>(cancellationToken: cancellationToken))
        {
            await batcher.AddAsync(new TableTransactionAction(actionType, CloneForWrite(entity)), cancellationToken);
        }

        await batcher.FlushAsync(cancellationToken);
    }

    private static async Task ExecuteRenameTableAsync(
        TableServiceClient serviceClient,
        RenameTableOperation operation,
        int chunkSize,
        CancellationToken cancellationToken)
    {
        // The old table is deleted last, so only the new table is left when an earlier attempt already completed.
        if (!await TableExistsAsync(serviceClient, operation.OldTableName, cancellationToken))
        {
            if (await TableExistsAsync(serviceClient, operation.NewTableName, cancellationToken))
            {
                return;
            }

            throw new InvalidOperationException(
                $"Table '{operation.OldTableName}' can't be renamed to '{operation.NewTableName}', because neither table exists.");
        }

        await CopyTableAsync(serviceClient, operation.OldTableName, operation.NewTableName, overwrite: true, chunkSize, cancellationToken);
        await DeleteTableAsync(serviceClient, operation.OldTableName, cancellationToken);
    }

    // Reading the table finds it regardless of the casing of its name, unlike listing tables by name.
    private static async Task<bool> TableExistsAsync(TableServiceClient serviceClient, string tableName, CancellationToken cancellationToken)
    {
        try
        {
            await using IAsyncEnumerator<TableEntity> enumerator = serviceClient.GetTableClient(tableName)
                .QueryAsync<TableEntity>(maxPerPage: 1, cancellationToken: cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            _ = await enumerator.MoveNextAsync();
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
    }

    private static async Task UpdateEntitiesAsync(
        TableServiceClient serviceClient,
        string tableName,
        string? filter,
        Func<TableEntity, TableTransactionAction?> buildAction,
        int chunkSize,
        CancellationToken cancellationToken)
    {
        TableClient tableClient = serviceClient.GetTableClient(tableName);
        PartitionBatcher batcher = new(tableClient, chunkSize, buildAction, filter);

        await foreach (TableEntity entity in tableClient.QueryAsync<TableEntity>(filter, cancellationToken: cancellationToken))
        {
            if (buildAction(entity) is { } action)
            {
                await batcher.AddAsync(action, cancellationToken);
            }
        }

        await batcher.FlushAsync(cancellationToken);
    }

    private static TableTransactionAction? BuildAddPropertyAction(TableEntity entity, AddEntityPropertyOperation operation)
    {
        bool hasProperty = entity.ContainsKey(operation.PropertyName);
        if (hasProperty && !operation.OverwriteExisting)
        {
            return null;
        }

        if (operation.DefaultValue is null)
        {
            if (!hasProperty)
            {
                return null;
            }

            TableEntity replaced = CloneForWrite(entity);
            _ = replaced.Remove(operation.PropertyName);
            return new TableTransactionAction(TableTransactionActionType.UpdateReplace, replaced, entity.ETag);
        }

        TableEntity patch = new(entity.PartitionKey, entity.RowKey)
        {
            [operation.PropertyName] = operation.DefaultValue
        };

        return new TableTransactionAction(TableTransactionActionType.UpdateMerge, patch, entity.ETag);
    }

    private static TableTransactionAction? BuildRenamePropertyAction(TableEntity entity, RenameEntityPropertyOperation operation)
    {
        if (!entity.TryGetValue(operation.OldPropertyName, out object? value))
        {
            return null;
        }

        TableEntity updated = CloneForWrite(entity);
        _ = updated.Remove(operation.OldPropertyName);
        if (value is not null)
        {
            updated[operation.NewPropertyName] = value;
        }

        return new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, entity.ETag);
    }

    private static TableTransactionAction? BuildRemovePropertyAction(TableEntity entity, RemoveEntityPropertyOperation operation)
    {
        if (!entity.ContainsKey(operation.PropertyName))
        {
            return null;
        }

        TableEntity updated = CloneForWrite(entity);
        _ = updated.Remove(operation.PropertyName);
        return new TableTransactionAction(TableTransactionActionType.UpdateReplace, updated, entity.ETag);
    }

    private static TableTransactionAction? BuildTransformAction(TableEntity entity, TransformEntitiesOperation operation)
    {
        TableEntity? transformed = operation.Transform(CloneForTransform(entity));
        if (transformed is null)
        {
            return null;
        }

        if (!string.Equals(transformed.PartitionKey, entity.PartitionKey, StringComparison.Ordinal)
            || !string.Equals(transformed.RowKey, entity.RowKey, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"The transform of table '{operation.TableName}' changed the keys of the entity with partition key '{entity.PartitionKey}' and row key '{entity.RowKey}'. Changing keys during TransformEntities is not supported.");
        }

        return new TableTransactionAction(TableTransactionActionType.UpdateReplace, CloneForWrite(transformed), entity.ETag);
    }

    private static async Task ExecuteSeedEntitiesAsync(
        TableServiceClient serviceClient,
        SeedEntitiesOperation operation,
        int chunkSize,
        CancellationToken cancellationToken)
    {
        if (operation.Entities.Count == 0)
        {
            return;
        }

        TableClient tableClient = serviceClient.GetTableClient(operation.TableName);
        TableTransactionActionType actionType = operation.Upsert ? TableTransactionActionType.UpsertReplace : TableTransactionActionType.Add;
        PartitionBatcher batcher = new(tableClient, chunkSize);

        foreach (TableEntity entity in operation.Entities)
        {
            await batcher.AddAsync(new TableTransactionAction(actionType, CloneForWrite(entity)), cancellationToken);
        }

        await batcher.FlushAsync(cancellationToken);
    }

    private static bool IsSystemProperty(string key)
        => string.Equals(key, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal)
            || string.Equals(key, nameof(ITableEntity.RowKey), StringComparison.Ordinal)
            || string.Equals(key, nameof(ITableEntity.Timestamp), StringComparison.Ordinal)
            || string.Equals(key, ODataETagPropertyName, StringComparison.Ordinal);

    private static TableEntity CloneForWrite(TableEntity source)
    {
        TableEntity clone = new(source.PartitionKey, source.RowKey);

        foreach (KeyValuePair<string, object> pair in source)
        {
            if (IsSystemProperty(pair.Key))
            {
                continue;
            }

            clone[pair.Key] = pair.Value;
        }

        return clone;
    }

    private static TableEntity CloneForTransform(TableEntity source)
    {
        TableEntity clone = CloneForWrite(source);
        clone.Timestamp = source.Timestamp;
        clone.ETag = source.ETag;
        return clone;
    }
}
