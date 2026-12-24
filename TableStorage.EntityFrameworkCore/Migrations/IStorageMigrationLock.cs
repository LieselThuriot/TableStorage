namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// A migration lock that can be lost while it's held, for example because it couldn't be renewed in time.
/// An <see cref="IStorageMigrationHistoryRepository"/> can return it from its lock methods to stop the migrator when that happens.
/// </summary>
public interface IStorageMigrationLock : IAsyncDisposable
{
    /// <summary>
    /// Is cancelled when the lock is lost. Releasing the lock doesn't cancel it.
    /// </summary>
    public CancellationToken LockLostToken { get; }

    /// <exception cref="InvalidOperationException">The lock is lost.</exception>
    public void ThrowIfLost();
}
