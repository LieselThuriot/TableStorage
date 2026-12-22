using Microsoft.EntityFrameworkCore.Query;
using TableStorage.EntityFrameworkCore.Query;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageQueryContextFactory(
    QueryContextDependencies dependencies,
    IEnumerable<IStorageBackend> backends)
    : IQueryContextFactory
{
    public QueryContext Create() => new TableStorageQueryContext(dependencies, backends);
}
