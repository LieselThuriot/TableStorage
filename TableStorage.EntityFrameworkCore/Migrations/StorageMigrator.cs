using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace TableStorage.EntityFrameworkCore.Migrations;

public sealed class StorageMigrator(
    ICurrentDbContext currentDbContext,
    IDbContextOptions contextOptions,
    IServiceProvider serviceProvider,
    IStorageMigrationsAssembly migrationsAssembly,
    IEnumerable<IStorageMigrationHistoryRepository> historyRepositories,
    IEnumerable<IStorageMigrationOperationExecutor> operationExecutors)
    : IStorageMigrator
{
    private static readonly string s_productVersion = typeof(StorageMigration).Assembly.GetName().Version?.ToString() ?? string.Empty;

    private readonly IStorageMigrationHistoryRepository[] _historyRepositories = [.. historyRepositories];
    private readonly IStorageMigrationOperationExecutor[] _operationExecutors = [.. operationExecutors];
    private readonly TableStorageOptionsExtension _options = contextOptions.FindExtension<TableStorageOptionsExtension>() ?? new();

    public async Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default)
    {
        ValidateTarget(targetMigration);
        IStorageMigrationHistoryRepository history = GetHistoryRepository();

        await using IAsyncDisposable? migrationLock = _options.MigrationLockEnabled
            ? await history.AcquireLockAsync(_options.MigrationLockTimeout, cancellationToken)
            : null;

        if (migrationLock is not IStorageMigrationLock losableLock)
        {
            await ApplyAsync(history, targetMigration, losableLock: null, cancellationToken);
            return;
        }

        using var linkedSource = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, losableLock.LockLostToken);

        try
        {
            await ApplyAsync(history, targetMigration, losableLock, linkedSource.Token);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            losableLock.ThrowIfLost();
            throw;
        }
    }

    private async Task ApplyAsync(
        IStorageMigrationHistoryRepository history,
        string? targetMigration,
        IStorageMigrationLock? losableLock,
        CancellationToken cancellationToken)
    {
        await history.EnsureCreatedAsync(cancellationToken);
        StorageMigrationContext context = new(currentDbContext.Context, serviceProvider);

        foreach (MigrationStep step in CreatePlan(targetMigration, await history.GetAppliedMigrationsAsync(cancellationToken)))
        {
            cancellationToken.ThrowIfCancellationRequested();

            foreach ((StorageMigrationOperation operation, IStorageMigrationOperationExecutor executor) in step.Commands)
            {
                losableLock?.ThrowIfLost();
                await executor.ExecuteAsync(operation, context, cancellationToken);
            }

            losableLock?.ThrowIfLost();

            // The migration has completed, so its history must be updated even when cancellation was requested meanwhile.
            if (step.IsRollback)
            {
                await history.DeleteMigrationAsync(step.MigrationId, CancellationToken.None);
            }
            else
            {
                await history.RecordMigrationAsync(CreateHistoryRow(step.MigrationId), CancellationToken.None);
            }
        }
    }

    public IReadOnlyList<string> GetMigrations() => [.. migrationsAssembly.Migrations.Keys];

    public async Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
        => GetOrderedIds(await GetHistoryRepository().GetAppliedMigrationsAsync(cancellationToken));

    public async Task<IReadOnlyList<string>> GetPendingMigrationsAsync(CancellationToken cancellationToken = default)
        => [.. GetMigrations().Except(await GetAppliedMigrationsAsync(cancellationToken), StringComparer.Ordinal)];

    private static string[] GetOrderedIds(IReadOnlyList<StorageMigrationHistoryRow> rows)
        => [.. rows.Select(row => row.MigrationId).Order(StringComparer.Ordinal)];

    private static StorageMigrationHistoryRow CreateHistoryRow(string migrationId)
        => new(migrationId, s_productVersion, DateTimeOffset.UtcNow);

    private void ValidateTarget(string? targetMigration)
    {
        if (targetMigration is not (null or StorageMigration.InitialDatabase)
            && !migrationsAssembly.Migrations.ContainsKey(targetMigration))
        {
            throw new InvalidOperationException(
                $"The target migration '{targetMigration}' was not found in assembly '{migrationsAssembly.Assembly.GetName().Name}' for context '{currentDbContext.Context.GetType().Name}'.");
        }
    }

    private IStorageMigrationHistoryRepository GetHistoryRepository()
        => _historyRepositories.Where(repository => repository.IsAvailable).MaxBy(repository => repository.Priority)
            ?? throw new InvalidOperationException(
                $"No migration history store is available for context '{currentDbContext.Context.GetType().Name}'. Configure Table Storage using UseTableStorage(...) to use migrations.");

    /// <summary>
    /// Builds every step before anything is executed, so unsupported rollbacks and operations fail without partial changes.
    /// </summary>
    private List<MigrationStep> CreatePlan(string? targetMigration, IReadOnlyList<StorageMigrationHistoryRow> appliedRows)
    {
        string[] applied = GetOrderedIds(appliedRows);
        IEnumerable<string> pending = GetMigrations().Except(applied, StringComparer.Ordinal);
        List<MigrationStep> steps = [];

        if (targetMigration is not null)
        {
            bool revertAll = targetMigration == StorageMigration.InitialDatabase;

            steps.AddRange(applied
                .Where(id => revertAll || string.CompareOrdinal(id, targetMigration) > 0)
                .Reverse()
                .Select(id => CreateStep(id, isRollback: true)));

            pending = revertAll ? [] : pending.Where(id => string.CompareOrdinal(id, targetMigration) <= 0);
        }

        steps.AddRange(pending.Select(id => CreateStep(id, isRollback: false)));
        return steps;
    }

    private MigrationStep CreateStep(string migrationId, bool isRollback)
    {
        StorageMigration migration = migrationsAssembly.CreateMigration(migrationId);
        StorageMigrationBuilder builder = new(currentDbContext.Context.Model);

        if (isRollback)
        {
            migration.Down(builder);
        }
        else
        {
            migration.Up(builder);
        }

        return new MigrationStep(
            migrationId,
            isRollback,
            [.. builder.Operations.Select(operation => (operation, GetExecutor(operation, migrationId)))]);
    }

    private IStorageMigrationOperationExecutor GetExecutor(StorageMigrationOperation operation, string migrationId)
        => Array.Find(_operationExecutors, executor => executor.CanExecute(operation))
            ?? throw new InvalidOperationException(
                $"No executor is registered for operation '{operation.GetType().Name}' in migration '{migrationId}'. Make sure the storage provider for this operation is configured, for example using UseBlobStorage(...) for blob operations.");

    private sealed record MigrationStep(
        string MigrationId,
        bool IsRollback,
        IReadOnlyList<(StorageMigrationOperation Operation, IStorageMigrationOperationExecutor Executor)> Commands);
}