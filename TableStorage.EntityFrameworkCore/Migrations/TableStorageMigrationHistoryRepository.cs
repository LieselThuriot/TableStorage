using System.Diagnostics;
using Azure;
using Azure.Data.Tables;
using Azure.Data.Tables.Models;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Migrations.Internal;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Stores the migration history and the migration lock in an Azure Table, partitioned by context type.
/// </summary>
public sealed class TableStorageMigrationHistoryRepository : IStorageMigrationHistoryRepository
{
    private const string LockIdProperty = "LockId";
    private const string AcquiredAtProperty = "AcquiredAtUtc";
    private const string ExpiresAtProperty = "ExpiresAtUtc";
    private const string ProductVersionProperty = nameof(StorageMigrationHistoryRow.ProductVersion);
    private const string AppliedAtProperty = nameof(StorageMigrationHistoryRow.AppliedAtUtc);

    private readonly TableStorageClientProvider _clientProvider;
    private readonly string _partitionKey;
    private readonly string _tableName;
    private readonly bool _lockEnabled;

    public TableStorageMigrationHistoryRepository(
        TableStorageClientProvider clientProvider,
        ICurrentDbContext currentDbContext,
        IDbContextOptions contextOptions)
    {
        ArgumentNullException.ThrowIfNull(clientProvider);
        ArgumentNullException.ThrowIfNull(currentDbContext);
        ArgumentNullException.ThrowIfNull(contextOptions);

        TableStorageOptionsExtension extension = contextOptions.FindExtension<TableStorageOptionsExtension>() ?? new();

        _clientProvider = clientProvider;
        // Unlike FullName, ToString() has no assembly versions in generic arguments, so the key is stable.
        _partitionKey = StorageMigrationKeys.Sanitize(currentDbContext.Context.GetType().ToString());
        _tableName = extension.MigrationsHistoryTableName;
        _lockEnabled = extension.MigrationLockEnabled;
        IsAvailable = extension.IsTableStorageExplicitlyConfigured;
    }

    public int Priority => 100;

    public bool IsAvailable { get; }

    /// <summary>
    /// How long the stored lock is valid without being renewed.
    /// </summary>
    internal TimeSpan LockLifetime { get; set; } = TimeSpan.FromMinutes(5);

    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            await using IAsyncEnumerator<TableEntity> enumerator = GetTableClient()
                .QueryAsync<TableEntity>(GetHistoryFilter(), maxPerPage: 1, cancellationToken: cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            _ = await enumerator.MoveNextAsync();
            return true;
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return false;
        }
    }

    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        if (!await TryCreateTableAsync(GetTableClient(), cancellationToken))
        {
            throw CreateTableBeingDeletedException();
        }
    }

    public async Task<IReadOnlyList<StorageMigrationHistoryRow>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
    {
        List<StorageMigrationHistoryRow> rows = [];

        try
        {
            await foreach (TableEntity entity in GetTableClient().QueryAsync<TableEntity>(GetHistoryFilter(), cancellationToken: cancellationToken))
            {
                rows.Add(ToHistoryRow(entity));
            }
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return [];
        }

        return rows;
    }

    public Task RecordMigrationAsync(StorageMigrationHistoryRow row, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(row);

        return GetTableClient().UpsertEntityAsync(ToEntity(row), TableUpdateMode.Replace, cancellationToken);
    }

    public Task DeleteMigrationAsync(string migrationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationId);

        return GetTableClient().DeleteEntityAsync(_partitionKey, migrationId, ETag.All, cancellationToken);
    }

    public async Task<IAsyncDisposable> AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        if (!_lockEnabled)
        {
            return NoOpLock.Instance;
        }

        TableClient table = GetTableClient();
        string lockId = Guid.NewGuid().ToString("N");
        long startedAt = Stopwatch.GetTimestamp();

        for (int attempt = 0; ; attempt++)
        {
            long attemptedAt = Stopwatch.GetTimestamp();
            DateTimeOffset acquiredAt = DateTimeOffset.UtcNow;

            if (await TryAcquireLockAsync(table, lockId, acquiredAt, cancellationToken) is { } etag)
            {
                return new MigrationLock(this, table, lockId, acquiredAt, etag, attemptedAt);
            }

            await Task.Delay(GetRetryDelay(attempt, startedAt, timeout), cancellationToken);
        }
    }

    private async Task<ETag?> TryAcquireLockAsync(TableClient table, string lockId, DateTimeOffset acquiredAt, CancellationToken cancellationToken)
    {
        if (!await TryCreateTableAsync(table, cancellationToken))
        {
            return null;
        }

        TableEntity lockEntity = CreateLockEntity(lockId, acquiredAt);

        try
        {
            return GetETag(await table.AddEntityAsync(lockEntity, cancellationToken));
        }
        catch (RequestFailedException ex) when (ex.Status == 409 && ex.ErrorCode != TableErrorCode.TableBeingDeleted)
        {
            // Another lock exists; it's inspected below.
        }
        catch (RequestFailedException ex) when (IsLockContention(ex))
        {
            return null;
        }

        try
        {
            NullableResponse<TableEntity> existing = await table.GetEntityIfExistsAsync<TableEntity>(
                _partitionKey,
                StorageMigrationKeys.LockKey,
                cancellationToken: cancellationToken);
            if (!existing.HasValue)
            {
                return null;
            }

            TableEntity current = existing.Value!;
            if (IsOwnedBy(current, lockId))
            {
                return current.ETag;
            }

            return IsExpired(current)
                ? GetETag(await table.UpdateEntityAsync(lockEntity, current.ETag, TableUpdateMode.Replace, cancellationToken))
                : null;
        }
        catch (RequestFailedException ex) when (IsLockContention(ex))
        {
            return null;
        }
    }

    private TableClient GetTableClient() => _clientProvider.GetRequiredServiceClient().GetTableClient(_tableName);

    private string GetHistoryFilter()
        => TableClient.CreateQueryFilter($"PartitionKey eq {_partitionKey} and RowKey ne {StorageMigrationKeys.LockKey}");

    private TableEntity ToEntity(StorageMigrationHistoryRow row)
        => new(_partitionKey, row.MigrationId)
        {
            [ProductVersionProperty] = row.ProductVersion,
            [AppliedAtProperty] = row.AppliedAtUtc
        };

    private static StorageMigrationHistoryRow ToHistoryRow(TableEntity entity)
        => new(
            entity.RowKey,
            entity.GetString(ProductVersionProperty) ?? string.Empty,
            entity.GetDateTimeOffset(AppliedAtProperty) ?? entity.Timestamp ?? default);

    private TableEntity CreateLockEntity(string lockId, DateTimeOffset acquiredAt)
        => new(_partitionKey, StorageMigrationKeys.LockKey)
        {
            [LockIdProperty] = lockId,
            [AcquiredAtProperty] = acquiredAt,
            [ExpiresAtProperty] = DateTimeOffset.UtcNow + LockLifetime
        };

    // The client retries transient failures, so a conflict can be caused by our own earlier request.
    private static bool IsOwnedBy(TableEntity lockEntity, string lockId)
        => string.Equals(lockEntity.GetString(LockIdProperty), lockId, StringComparison.Ordinal);

    private static bool IsExpired(TableEntity lockEntity)
        => lockEntity.GetDateTimeOffset(ExpiresAtProperty) is not { } expiresAt || expiresAt <= DateTimeOffset.UtcNow;

    private static bool IsLockContention(RequestFailedException exception)
        => exception.Status is 404 or 409 or 412;

    private static ETag GetETag(Response response)
        => response.Headers.ETag ?? throw new InvalidOperationException("The storage service didn't return an ETag for the migration lock.");

    private TimeSpan GetRetryDelay(int attempt, long startedAt, TimeSpan timeout)
    {
        TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(startedAt);
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeoutException(
                $"The migration lock in table '{_tableName}' couldn't be acquired within {timeout}. Another process may be migrating, or the table may be in the process of being deleted. A lock abandoned by a crashed process expires after {LockLifetime}.");
        }

        double backoff = Math.Min(2000, 100 * Math.Pow(2, Math.Min(attempt, 10)));
        var delay = TimeSpan.FromMilliseconds(backoff * (0.5 + (Random.Shared.NextDouble() / 2)));
        return delay < remaining ? delay : remaining;
    }

    private static async Task<bool> TryCreateTableAsync(TableClient table, CancellationToken cancellationToken)
    {
        try
        {
            _ = await table.CreateAsync(cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            return ex.ErrorCode != TableErrorCode.TableBeingDeleted;
        }

        return true;
    }

    private InvalidOperationException CreateTableBeingDeletedException()
        => new($"The migrations history table '{_tableName}' is being deleted. Try again once the deletion has completed.");

    private sealed class MigrationLock : RenewingMigrationLock
    {
        private readonly TableStorageMigrationHistoryRepository _repository;
        private readonly TableClient _table;
        private readonly string _lockId;
        private readonly DateTimeOffset _acquiredAt;

        public MigrationLock(
            TableStorageMigrationHistoryRepository repository,
            TableClient table,
            string lockId,
            DateTimeOffset acquiredAt,
            ETag etag,
            long attemptedAt)
            : base(etag, repository.LockLifetime, attemptedAt)
        {
            _repository = repository;
            _table = table;
            _lockId = lockId;
            _acquiredAt = acquiredAt;
            StartRenewal();
        }

        protected override async Task<ETag?> RenewAsync(ETag etag, CancellationToken cancellationToken)
        {
            try
            {
                TableEntity lockEntity = _repository.CreateLockEntity(_lockId, _acquiredAt);
                return GetETag(await _table.UpdateEntityAsync(lockEntity, etag, TableUpdateMode.Replace, cancellationToken));
            }
            catch (RequestFailedException ex) when (IsLockContention(ex))
            {
                // The owner is inspected below, because the client may have retried a renewal that already succeeded.
            }

            NullableResponse<TableEntity> existing = await _table.GetEntityIfExistsAsync<TableEntity>(
                _repository._partitionKey,
                StorageMigrationKeys.LockKey,
                cancellationToken: cancellationToken);
            return existing.HasValue && IsOwnedBy(existing.Value!, _lockId) ? existing.Value!.ETag : null;
        }

        protected override Task ReleaseAsync(ETag etag)
            => _table.DeleteEntityAsync(_repository._partitionKey, StorageMigrationKeys.LockKey, etag);
    }

    private sealed class NoOpLock : IAsyncDisposable
    {
        public static readonly NoOpLock Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}