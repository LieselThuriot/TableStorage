using System.Diagnostics;
using System.Text.Json;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.Blobs.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Migrations.Internal;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations;

/// <summary>
/// Stores the migration history and the migration lock as JSON blobs in an Azure Blob container, prefixed by context type.
/// </summary>
public sealed class BlobStorageMigrationHistoryRepository : IStorageMigrationHistoryRepository
{
    private const string LockFileName = "__migration-lock.json";
    private const string JsonExtension = ".json";

    private static readonly BlobHttpHeaders s_jsonHeaders = new() { ContentType = "application/json" };

    private readonly BlobStorageClientProvider _clientProvider;
    private readonly string _contextPrefix;
    private readonly string _lockBlobName;
    private readonly string _containerName;
    private readonly bool _lockEnabled;

    public BlobStorageMigrationHistoryRepository(
        BlobStorageClientProvider clientProvider,
        ICurrentDbContext currentDbContext,
        IDbContextOptions contextOptions)
    {
        ArgumentNullException.ThrowIfNull(clientProvider);
        ArgumentNullException.ThrowIfNull(currentDbContext);
        ArgumentNullException.ThrowIfNull(contextOptions);

        BlobStorageOptionsExtension? blobExtension = contextOptions.FindExtension<BlobStorageOptionsExtension>();
#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore options extension and key helper shared with the companion Blobs provider.
        TableStorageOptionsExtension tableExtension = contextOptions.FindExtension<TableStorageOptionsExtension>() ?? new();

        _clientProvider = clientProvider;
        // Unlike FullName, ToString() has no assembly versions in generic arguments, so the key is stable.
        _contextPrefix = StorageMigrationKeys.Sanitize(currentDbContext.Context.GetType().ToString()) + "/";
        _lockBlobName = _contextPrefix + LockFileName;
        _containerName = blobExtension?.MigrationsHistoryContainerName ?? BlobStorageOptionsExtension.DefaultMigrationsHistoryContainerName;
        _lockEnabled = tableExtension.MigrationLockEnabled;
#pragma warning restore EF1001
        IsAvailable = blobExtension is not null;
    }

    public int Priority => 50;

    public bool IsAvailable { get; }

    /// <summary>
    /// How long the stored lock is valid without being renewed.
    /// </summary>
    internal TimeSpan LockLifetime { get; set; } = TimeSpan.FromMinutes(5);

    public async Task<bool> ExistsAsync(CancellationToken cancellationToken = default)
        => (await GetContainerClient().ExistsAsync(cancellationToken)).Value;

    public async Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        if (!await TryCreateContainerAsync(GetContainerClient(), cancellationToken))
        {
            throw CreateContainerBeingDeletedException();
        }
    }

    public async Task<IReadOnlyList<StorageMigrationHistoryRow>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
    {
        List<StorageMigrationHistoryRow> rows = [];
        BlobContainerClient container = GetContainerClient();

        try
        {
            await foreach (BlobItem item in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: _contextPrefix, cancellationToken: cancellationToken))
            {
                if (!IsHistoryBlob(item.Name))
                {
                    continue;
                }

                try
                {
                    Response<BlobDownloadResult> download = await container.GetBlobClient(item.Name).DownloadContentAsync(cancellationToken);
                    HistoryBlobRecord? record = JsonSerializer.Deserialize<HistoryBlobRecord>(download.Value.Content);
                    if (record is not null)
                    {
                        rows.Add(new StorageMigrationHistoryRow(record.MigrationId, record.ProductVersion, record.AppliedAtUtc));
                    }
                }
                catch (RequestFailedException ex) when (ex.Status == 404)
                {
                    // Blob was removed concurrently.
                }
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

        BinaryData data = SerializeHistoryRow(row);
        return GetContainerClient()
            .GetBlobClient(GetHistoryBlobName(row.MigrationId))
            .UploadAsync(data, new BlobUploadOptions { HttpHeaders = s_jsonHeaders }, cancellationToken);
    }

    public Task DeleteMigrationAsync(string migrationId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(migrationId);

        return GetContainerClient().GetBlobClient(GetHistoryBlobName(migrationId)).DeleteIfExistsAsync(cancellationToken: cancellationToken);
    }

    public async Task<IAsyncDisposable> AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        if (!_lockEnabled)
        {
            return NoOpLock.Instance;
        }

        BlobContainerClient container = GetContainerClient();
        BlobClient lockBlob = container.GetBlobClient(_lockBlobName);
        string lockId = Guid.NewGuid().ToString("N");
        long startedAt = Stopwatch.GetTimestamp();

        for (int attempt = 0; ; attempt++)
        {
            long attemptedAt = Stopwatch.GetTimestamp();
            DateTimeOffset acquiredAt = DateTimeOffset.UtcNow;

            if (await TryAcquireLockAsync(container, lockBlob, lockId, acquiredAt, cancellationToken) is { } etag)
            {
                return new MigrationLock(this, lockBlob, lockId, acquiredAt, etag, attemptedAt);
            }

            await Task.Delay(GetRetryDelay(attempt, startedAt, timeout), cancellationToken);
        }
    }

    private async Task<ETag?> TryAcquireLockAsync(
        BlobContainerClient container,
        BlobClient lockBlob,
        string lockId,
        DateTimeOffset acquiredAt,
        CancellationToken cancellationToken)
    {
        if (!await TryCreateContainerAsync(container, cancellationToken))
        {
            return null;
        }

        BinaryData lockData = CreateLockPayload(lockId, acquiredAt);

        try
        {
            Response<BlobContentInfo> response = await lockBlob.UploadAsync(
                lockData,
                new BlobUploadOptions
                {
                    HttpHeaders = s_jsonHeaders,
                    Conditions = new BlobRequestConditions { IfNoneMatch = ETag.All }
                },
                cancellationToken);
            return response.Value.ETag;
        }
        catch (RequestFailedException ex) when (ex.Status is 409 or 412 && ex.ErrorCode != BlobErrorCode.ContainerBeingDeleted)
        {
            // Another lock exists; it's inspected below.
        }
        catch (RequestFailedException ex) when (IsLockContention(ex))
        {
            return null;
        }

        try
        {
            Response<BlobDownloadResult> existing = await lockBlob.DownloadContentAsync(cancellationToken);
            ETag existingETag = existing.Value.Details.ETag;
            LockBlobRecord? current = JsonSerializer.Deserialize<LockBlobRecord>(existing.Value.Content);

            if (current is not null && IsOwnedBy(current, lockId))
            {
                return existingETag;
            }

            if (current is null || IsExpired(current))
            {
                Response<BlobContentInfo> takeover = await lockBlob.UploadAsync(
                    lockData,
                    new BlobUploadOptions
                    {
                        HttpHeaders = s_jsonHeaders,
                        Conditions = new BlobRequestConditions { IfMatch = existingETag }
                    },
                    cancellationToken);
                return takeover.Value.ETag;
            }

            return null;
        }
        catch (RequestFailedException ex) when (IsLockContention(ex))
        {
            return null;
        }
    }

    private BlobContainerClient GetContainerClient()
        => _clientProvider.GetRequiredServiceClient().GetBlobContainerClient(_containerName);

    private string GetHistoryBlobName(string migrationId) => _contextPrefix + migrationId + JsonExtension;

    private bool IsHistoryBlob(string blobName)
        => !string.Equals(blobName, _lockBlobName, StringComparison.Ordinal)
            && blobName.EndsWith(JsonExtension, StringComparison.Ordinal);

    private static BinaryData SerializeHistoryRow(StorageMigrationHistoryRow row)
        => BinaryData.FromObjectAsJson(new HistoryBlobRecord(row.MigrationId, row.ProductVersion, row.AppliedAtUtc));

    private BinaryData CreateLockPayload(string lockId, DateTimeOffset acquiredAt)
        => BinaryData.FromObjectAsJson(new LockBlobRecord(lockId, acquiredAt, DateTimeOffset.UtcNow + LockLifetime));

    // The client retries transient failures, so a conflict can be caused by our own earlier request.
    private static bool IsOwnedBy(LockBlobRecord lockRecord, string lockId)
        => string.Equals(lockRecord.LockId, lockId, StringComparison.Ordinal);

    private static bool IsExpired(LockBlobRecord lockRecord)
        => lockRecord.ExpiresAtUtc <= DateTimeOffset.UtcNow;

    private static bool IsLockContention(RequestFailedException exception)
        => exception.Status is 404 or 409 or 412;

    private TimeSpan GetRetryDelay(int attempt, long startedAt, TimeSpan timeout)
    {
        TimeSpan remaining = timeout - Stopwatch.GetElapsedTime(startedAt);
        if (remaining <= TimeSpan.Zero)
        {
            throw new TimeoutException(
                $"The migration lock in container '{_containerName}' couldn't be acquired within {timeout}. Another process may be migrating, or the container may be in the process of being deleted. A lock abandoned by a crashed process expires after {LockLifetime}.");
        }

        double backoff = Math.Min(2000, 100 * Math.Pow(2, Math.Min(attempt, 10)));
        var delay = TimeSpan.FromMilliseconds(backoff * (0.5 + (Random.Shared.NextDouble() / 2)));
        return delay < remaining ? delay : remaining;
    }

    private static async Task<bool> TryCreateContainerAsync(BlobContainerClient container, CancellationToken cancellationToken)
    {
        try
        {
            _ = await container.CreateAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException ex) when (ex.Status == 409)
        {
            return ex.ErrorCode != BlobErrorCode.ContainerBeingDeleted;
        }

        return true;
    }

    private InvalidOperationException CreateContainerBeingDeletedException()
        => new($"The migrations history container '{_containerName}' is being deleted. Try again once the deletion has completed.");

    private sealed record HistoryBlobRecord(string MigrationId, string ProductVersion, DateTimeOffset AppliedAtUtc);

    private sealed record LockBlobRecord(string LockId, DateTimeOffset AcquiredAtUtc, DateTimeOffset ExpiresAtUtc);

#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore lock shared with the companion Blobs provider.
    private sealed class MigrationLock : RenewingMigrationLock
    {
        private readonly BlobStorageMigrationHistoryRepository _repository;
        private readonly BlobClient _lockBlob;
        private readonly string _lockId;
        private readonly DateTimeOffset _acquiredAt;

        public MigrationLock(
            BlobStorageMigrationHistoryRepository repository,
            BlobClient lockBlob,
            string lockId,
            DateTimeOffset acquiredAt,
            ETag etag,
            long attemptedAt)
            : base(etag, repository.LockLifetime, attemptedAt)
        {
            _repository = repository;
            _lockBlob = lockBlob;
            _lockId = lockId;
            _acquiredAt = acquiredAt;
            StartRenewal();
        }

        protected override async Task<ETag?> RenewAsync(ETag etag, CancellationToken cancellationToken)
        {
            try
            {
                Response<BlobContentInfo> renewal = await _lockBlob.UploadAsync(
                    _repository.CreateLockPayload(_lockId, _acquiredAt),
                    new BlobUploadOptions
                    {
                        HttpHeaders = s_jsonHeaders,
                        Conditions = new BlobRequestConditions { IfMatch = etag }
                    },
                    cancellationToken);
                return renewal.Value.ETag;
            }
            catch (RequestFailedException ex) when (IsLockContention(ex))
            {
                // The owner is inspected below, because the client may have retried a renewal that already succeeded.
            }

            try
            {
                Response<BlobDownloadResult> existing = await _lockBlob.DownloadContentAsync(cancellationToken);
                LockBlobRecord? current = JsonSerializer.Deserialize<LockBlobRecord>(existing.Value.Content);
                return current is not null && IsOwnedBy(current, _lockId) ? existing.Value.Details.ETag : null;
            }
            catch (RequestFailedException ex) when (IsLockContention(ex))
            {
                return null;
            }
        }

        protected override Task ReleaseAsync(ETag etag)
            => _lockBlob.DeleteAsync(conditions: new BlobRequestConditions { IfMatch = etag });
    }
#pragma warning restore EF1001

    private sealed class NoOpLock : IAsyncDisposable
    {
        public static readonly NoOpLock Instance = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
