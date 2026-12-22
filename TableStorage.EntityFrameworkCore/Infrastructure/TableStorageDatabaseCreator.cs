using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageDatabaseCreator(
    IEnumerable<IStorageBackend> backends,
    IModel model)
    : IDatabaseCreator
{
    private readonly IStorageBackend[] _backends = [.. backends];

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

        return deleted;
    }
}