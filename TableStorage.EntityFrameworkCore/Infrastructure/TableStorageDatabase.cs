using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.EntityFrameworkCore.Update;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageDatabase(
    DatabaseDependencies dependencies,
    IEnumerable<IStorageBackend> backends)
    : Database(dependencies)
{
    private readonly IStorageBackend[] _backends = [.. backends];

    public override int SaveChanges(IList<IUpdateEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return 0;
        }

        int affected = 0;
        foreach ((IStorageBackend backend, List<IUpdateEntry> backendEntries) in PartitionEntries(entries))
        {
            affected += backend.SaveChanges(backendEntries);
        }

        return affected;
    }

    public override async Task<int> SaveChangesAsync(IList<IUpdateEntry> entries, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entries);

        if (entries.Count == 0)
        {
            return 0;
        }

        int affected = 0;
        foreach ((IStorageBackend backend, List<IUpdateEntry> backendEntries) in PartitionEntries(entries))
        {
            affected += await backend.SaveChangesAsync(backendEntries, cancellationToken);
        }

        return affected;
    }

    private List<(IStorageBackend Backend, List<IUpdateEntry> Entries)> PartitionEntries(IList<IUpdateEntry> entries)
    {
        List<(IStorageBackend Backend, List<IUpdateEntry> Entries)> partitions = [];

        foreach (IUpdateEntry entry in entries)
        {
            IStorageBackend backend = FindBackend(entry.EntityType);
            List<IUpdateEntry>? bucket = null;

            foreach ((IStorageBackend existingBackend, List<IUpdateEntry> existingEntries) in partitions)
            {
                if (ReferenceEquals(existingBackend, backend))
                {
                    bucket = existingEntries;
                    break;
                }
            }

            if (bucket is null)
            {
                bucket = [];
                partitions.Add((backend, bucket));
            }

            bucket.Add(entry);
        }

        return partitions;
    }

    private IStorageBackend FindBackend(Microsoft.EntityFrameworkCore.Metadata.IEntityType entityType)
    {
        foreach (IStorageBackend backend in _backends)
        {
            if (backend.CanHandle(entityType))
            {
                return backend;
            }
        }

        throw new InvalidOperationException(
            $"No storage backend is registered for entity type '{entityType.DisplayName()}' with storage kind '{entityType.GetStorageKind() ?? "(default)"}'.");
    }
}