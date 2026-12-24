using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageDatabaseCreator(
    IEnumerable<IStorageBackend> backends,
    IModel model,
    IEnumerable<IStorageMigrationHistoryRepository> historyRepositories)
    : IDatabaseCreator
{
    private readonly IStorageBackend[] _backends = [.. backends];
    private readonly IStorageMigrationHistoryRepository[] _historyRepositories = [.. historyRepositories];

    public bool CanConnect()
    {
        bool anyConnected = false;

        foreach (IStorageBackend backend in _backends)
        {
            bool? result = backend.CanConnect();
            if (result == false)
            {
                return false;
            }

            if (result == true)
            {
                anyConnected = true;
            }
        }

        return anyConnected;
    }

    public async Task<bool> CanConnectAsync(CancellationToken cancellationToken = default)
    {
        bool anyConnected = false;

        foreach (IStorageBackend backend in _backends)
        {
            bool? result = await backend.CanConnectAsync(cancellationToken);
            if (result == false)
            {
                return false;
            }

            if (result == true)
            {
                anyConnected = true;
            }
        }

        return anyConnected;
    }

    public bool EnsureCreated()
    {
        bool created = false;
        foreach (IStorageBackend backend in _backends)
        {
            if (backend.EnsureCreated(model))
            {
                created = true;
            }
        }

        return created;
    }

    public async Task<bool> EnsureCreatedAsync(CancellationToken cancellationToken = default)
    {
        bool created = false;
        foreach (IStorageBackend backend in _backends)
        {
            if (await backend.EnsureCreatedAsync(model, cancellationToken))
            {
                created = true;
            }
        }

        return created;
    }

    public bool EnsureDeleted()
    {
        bool deleted = false;
        foreach (IStorageBackend backend in _backends)
        {
            if (backend.EnsureDeleted(model))
            {
                deleted = true;
            }
        }

#pragma warning disable VSTHRD002 // Runs on the thread pool, so blocking can't deadlock on the caller's synchronization context.
        Task.Run(() => ClearMigrationHistoryAsync(CancellationToken.None)).GetAwaiter().GetResult();
#pragma warning restore VSTHRD002
        return deleted;
    }

    public async Task<bool> EnsureDeletedAsync(CancellationToken cancellationToken = default)
    {
        bool deleted = false;
        foreach (IStorageBackend backend in _backends)
        {
            if (await backend.EnsureDeletedAsync(model, cancellationToken))
            {
                deleted = true;
            }
        }

        await ClearMigrationHistoryAsync(cancellationToken);
        return deleted;
    }

    // The history store can be shared with other contexts, so only the rows of this context are deleted.
    private async Task ClearMigrationHistoryAsync(CancellationToken cancellationToken)
    {
        foreach (IStorageMigrationHistoryRepository history in _historyRepositories)
        {
            if (!history.IsAvailable || !await history.ExistsAsync(cancellationToken))
            {
                continue;
            }

            foreach (StorageMigrationHistoryRow row in await history.GetAppliedMigrationsAsync(cancellationToken))
            {
                await history.DeleteMigrationAsync(row.MigrationId, cancellationToken);
            }
        }
    }
}