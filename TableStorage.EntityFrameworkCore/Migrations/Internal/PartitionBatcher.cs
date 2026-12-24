using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Microsoft.EntityFrameworkCore;

namespace TableStorage.EntityFrameworkCore.Migrations.Internal;

/// <summary>
/// Groups actions into transactions per partition, within the limits of the service and with bounded buffering.
/// </summary>
/// <param name="tableClient">The table that is written to.</param>
/// <param name="chunkSize">The maximum number of actions per transaction.</param>
/// <param name="rebuildAction">
/// Builds the action again from the current entity when it was changed concurrently, or returns <see langword="null"/>
/// to skip it. Conflicts aren't handled when this is <see langword="null"/>.
/// </param>
/// <param name="filter">The filter that an entity must still match before its action is rebuilt.</param>
internal sealed class PartitionBatcher(
    TableClient tableClient,
    int chunkSize,
    Func<TableEntity, TableTransactionAction?>? rebuildAction = null,
    string? filter = null)
{
    /// <summary>
    /// Stays well below the 4 MB limit of the service, because sizes are estimated.
    /// </summary>
    internal const int MaxBatchBytes = 3 * 1024 * 1024;
    internal const int MaxTotalBufferedActions = 1000;

    private const int MaxConflictAttempts = 3;
    private const int ActionOverheadBytes = 1024;
    private const int PropertyOverheadBytes = 64;

    private readonly Dictionary<string, Batch> _batches = [with(StringComparer.Ordinal)];
    private int _bufferedActions;

    public async Task AddAsync(TableTransactionAction action, CancellationToken cancellationToken)
    {
        int size = EstimateSize(action.Entity);

        if (TakeBatchWithoutRoom(action.Entity, size) is { } fullBatch)
        {
            await SubmitAsync(fullBatch, cancellationToken);
        }

        Append(action, size);

        if (TakeLargestBatchAtCapacity() is { } largestBatch)
        {
            await SubmitAsync(largestBatch, cancellationToken);
        }
    }

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        foreach (Batch batch in _batches.Values)
        {
            await SubmitAsync(batch, cancellationToken);
        }

        Clear();
    }

    /// <summary>
    /// Estimates an upper bound for the request size of an entity, where any escaped character takes 6 bytes in JSON.
    /// </summary>
    internal static int EstimateSize(ITableEntity entity)
    {
        // Keys are part of both the URL and the body.
        long size = ActionOverheadBytes + (3 * (EstimateSize(entity.PartitionKey) + EstimateSize(entity.RowKey)));

        if (entity is TableEntity tableEntity)
        {
            foreach (KeyValuePair<string, object?> property in tableEntity)
            {
                // Names are repeated for the type annotation.
                size += PropertyOverheadBytes + (2 * EstimateSize(property.Key)) + property.Value switch
                {
                    string value => EstimateSize(value),
                    byte[] value => EstimateBinarySize(value.Length),
                    BinaryData value => EstimateBinarySize(value.ToMemory().Length),
                    _ => 0
                };
            }
        }

        return (int)Math.Min(size, int.MaxValue);
    }

    private static long EstimateSize(string value)
    {
        long size = 0;
        foreach (char character in value)
        {
            size += character is >= ' ' and <= '~' and not ('"' or '\\' or '<' or '>' or '&' or '\'' or '+' or '`') ? 1 : 6;
        }

        return size;
    }

    // Base64 takes 4/3 of the length, and has some characters that may be escaped.
    private static long EstimateBinarySize(int length) => length * 3L / 2;

    private Batch? TakeBatchWithoutRoom(ITableEntity entity, int size)
    {
        if (!_batches.TryGetValue(entity.PartitionKey, out Batch? batch)
            || (batch.Actions.Count < chunkSize
                && (long)batch.Bytes + size <= MaxBatchBytes
                && !batch.RowKeys.Contains(entity.RowKey)))
        {
            return null;
        }

        return Take(batch);
    }

    private Batch? TakeLargestBatchAtCapacity()
        => _bufferedActions >= MaxTotalBufferedActions ? Take(_batches.Values.MaxBy(batch => batch.Actions.Count)!) : null;

    private Batch Take(Batch batch)
    {
        _ = _batches.Remove(batch.PartitionKey);
        _bufferedActions -= batch.Actions.Count;
        return batch;
    }

    private void Append(TableTransactionAction action, int size)
    {
        string partitionKey = action.Entity.PartitionKey;
        if (!_batches.TryGetValue(partitionKey, out Batch? batch))
        {
            batch = new Batch(partitionKey);
            _batches.Add(partitionKey, batch);
        }

        batch.Actions.Add(action);
        _ = batch.RowKeys.Add(action.Entity.RowKey);
        batch.Bytes += size;
        _bufferedActions++;
    }

    private void Clear()
    {
        _batches.Clear();
        _bufferedActions = 0;
    }

    private async Task SubmitAsync(Batch batch, CancellationToken cancellationToken)
    {
        try
        {
            _ = await tableClient.SubmitTransactionAsync(batch.Actions, cancellationToken);
        }
        catch (RequestFailedException ex) when (rebuildAction is not null && IsConflict(ex))
        {
            // The whole transaction was rejected, so every entity has to be written again.
            foreach (TableTransactionAction action in batch.Actions)
            {
                await ResolveConflictAsync(action.Entity, rebuildAction, cancellationToken);
            }
        }
    }

    private async Task ResolveConflictAsync(
        ITableEntity entity,
        Func<TableEntity, TableTransactionAction?> rebuild,
        CancellationToken cancellationToken)
    {
        for (int attempt = 1; ; attempt++)
        {
            TableEntity? current = null;
            await foreach (TableEntity match in tableClient.QueryAsync<TableEntity>(GetEntityFilter(entity), cancellationToken: cancellationToken))
            {
                current = match;
            }

            if (current is null || rebuild(current) is not { } action)
            {
                return;
            }

            try
            {
                _ = await tableClient.SubmitTransactionAsync([action], cancellationToken);
                return;
            }
            catch (RequestFailedException ex) when (IsConflict(ex))
            {
                ThrowIfLastAttempt(attempt, entity, ex);
            }
        }
    }

    // Queries by key instead of getting the entity, so entities that no longer match the filter are left alone.
    private string GetEntityFilter(ITableEntity entity)
    {
        string keyFilter = TableClient.CreateQueryFilter($"PartitionKey eq {entity.PartitionKey} and RowKey eq {entity.RowKey}");
        return string.IsNullOrWhiteSpace(filter) ? keyFilter : $"{keyFilter} and ({filter})";
    }

    private static bool IsConflict(RequestFailedException exception)
        => exception.Status == 412 || (exception.Status == 404 && exception.ErrorCode == TableErrorCode.ResourceNotFound);

    private void ThrowIfLastAttempt(int attempt, ITableEntity entity, RequestFailedException exception)
    {
        if (attempt >= MaxConflictAttempts)
        {
            throw new DbUpdateConcurrencyException(
                $"The entity with partition key '{entity.PartitionKey}' and row key '{entity.RowKey}' in table '{tableClient.Name}' couldn't be migrated, because it was changed concurrently during each of {MaxConflictAttempts} attempts.",
                exception);
        }
    }

    private sealed class Batch(string partitionKey)
    {
        public string PartitionKey { get; } = partitionKey;

        public List<TableTransactionAction> Actions { get; } = [];

        public HashSet<string> RowKeys { get; } = [with(StringComparer.Ordinal)];

        public int Bytes { get; set; }
    }
}
