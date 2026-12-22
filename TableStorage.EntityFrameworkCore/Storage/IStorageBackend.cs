using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Update;

namespace TableStorage.EntityFrameworkCore.Storage;

public interface IStorageBackend
{
    public string StorageKind { get; }

    public bool CanHandle(IReadOnlyEntityType entityType);

    public void ValidateEntityType(IEntityType entityType, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger);

    public bool? CanConnect();

    public Task<bool?> CanConnectAsync(CancellationToken cancellationToken = default);

    public bool EnsureCreated(IReadOnlyModel model);

    public Task<bool> EnsureCreatedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default);

    public bool EnsureDeleted(IReadOnlyModel model);

    public Task<bool> EnsureDeletedAsync(IReadOnlyModel model, CancellationToken cancellationToken = default);

    public int SaveChanges(IReadOnlyList<IUpdateEntry> entries);

    public Task<int> SaveChangesAsync(IReadOnlyList<IUpdateEntry> entries, CancellationToken cancellationToken = default);

    public Task<TEntity?> ExecutePointReadAsync<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select,
        CancellationToken cancellationToken = default)
        where TEntity : class;

    public TEntity? ExecutePointRead<TEntity>(
        IReadOnlyEntityType entityType,
        string partitionKey,
        string rowKey,
        IEnumerable<string>? select)
        where TEntity : class;

    public IAsyncEnumerable<TEntity> ExecuteQueryAsync<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        IEnumerable<string>? select,
        CancellationToken cancellationToken = default)
        where TEntity : class;

    public IEnumerable<TEntity> ExecuteQuery<TEntity>(
        IReadOnlyEntityType entityType,
        Expression<Func<TEntity, bool>>? filter,
        int? limit,
        IEnumerable<string>? select)
        where TEntity : class;
}
