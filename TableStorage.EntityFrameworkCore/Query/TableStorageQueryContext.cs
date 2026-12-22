using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Query;

public class TableStorageQueryContext : QueryContext
{
    private readonly IStorageBackend[] _backends;

    public TableStorageQueryContext(
        QueryContextDependencies dependencies,
        IEnumerable<IStorageBackend> backends)
        : base(dependencies)
    {
        ArgumentNullException.ThrowIfNull(backends);

        _backends = [.. backends];
    }

    public virtual IStorageBackend GetBackend(IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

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
