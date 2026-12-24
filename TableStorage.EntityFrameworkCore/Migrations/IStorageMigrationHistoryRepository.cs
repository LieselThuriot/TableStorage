namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Stores which migrations have been applied for the current context.
/// </summary>
public interface IStorageMigrationHistoryRepository
{
    /// <summary>
    /// The available repository with the highest priority is used.
    /// </summary>
    public int Priority { get; }

    /// <summary>
    /// Whether the storage service behind this repository is configured for the current context.
    /// </summary>
    public bool IsAvailable { get; }

    public Task<bool> ExistsAsync(CancellationToken cancellationToken = default);

    public Task EnsureCreatedAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Gets the applied migrations, or an empty list when the history store doesn't exist.
    /// </summary>
    public Task<IReadOnlyList<StorageMigrationHistoryRow>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default);

    public Task RecordMigrationAsync(StorageMigrationHistoryRow row, CancellationToken cancellationToken = default);

    public Task DeleteMigrationAsync(string migrationId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Acquires the migration lock, which is released on dispose. Called before <see cref="EnsureCreatedAsync"/>, so
    /// implementations must create any storage the lock itself needs.
    /// </summary>
    /// <exception cref="TimeoutException">The lock couldn't be acquired within <paramref name="timeout"/>.</exception>
    public Task<IAsyncDisposable> AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken = default);
}