namespace TableStorage.EntityFrameworkCore.Migrations;

public interface IStorageMigrator
{
    /// <summary>
    /// Migrates to <paramref name="targetMigration"/>, or applies all pending migrations when it's <see langword="null"/>.
    /// Use <see cref="StorageMigration.InitialDatabase"/> to revert all migrations.
    /// </summary>
    public Task MigrateAsync(string? targetMigration = null, CancellationToken cancellationToken = default);

    public IReadOnlyList<string> GetMigrations();

    public Task<IReadOnlyList<string>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default);

    public Task<IReadOnlyList<string>> GetPendingMigrationsAsync(CancellationToken cancellationToken = default);
}