using Microsoft.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Storage;

/// <summary>
/// Table Storage has no DbContext-level transactions; <c>SaveChanges</c> submits atomic entity-group batches instead.
/// This manager exists so EF Core services that depend on <see cref="IDbContextTransactionManager"/> (for example
/// <c>DatabaseFacade.EnsureCreatedAsync</c>) can be resolved.
/// </summary>
public sealed class TableStorageTransactionManager : IDbContextTransactionManager
{
    private const string NotSupportedMessage =
        "Azure Table Storage does not support DbContext transactions. SaveChanges already submits atomic batches per partition.";

    public IDbContextTransaction? CurrentTransaction => null;

    public IDbContextTransaction BeginTransaction()
        => throw new NotSupportedException(NotSupportedMessage);

    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromException<IDbContextTransaction>(new NotSupportedException(NotSupportedMessage));

    public void CommitTransaction()
        => throw new NotSupportedException(NotSupportedMessage);

    public Task CommitTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromException(new NotSupportedException(NotSupportedMessage));

    public void RollbackTransaction()
        => throw new NotSupportedException(NotSupportedMessage);

    public Task RollbackTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromException(new NotSupportedException(NotSupportedMessage));

    public void ResetState()
    {
    }

    public Task ResetStateAsync(CancellationToken cancellationToken = default)
        => Task.CompletedTask;
}
