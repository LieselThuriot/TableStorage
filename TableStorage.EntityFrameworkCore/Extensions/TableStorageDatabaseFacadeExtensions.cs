using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.EntityFrameworkCore.Migrations;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageDatabaseFacadeExtensions
{
    /// <inheritdoc cref="IStorageMigrator.MigrateAsync"/>
    public static Task MigrateStorageAsync(this DatabaseFacade databaseFacade, string? targetMigration = null, CancellationToken cancellationToken = default)
        => GetMigrator(databaseFacade).MigrateAsync(targetMigration, cancellationToken);

    public static IEnumerable<string> GetStorageMigrations(this DatabaseFacade databaseFacade)
        => GetMigrator(databaseFacade).GetMigrations();

    public static async Task<IEnumerable<string>> GetAppliedStorageMigrationsAsync(this DatabaseFacade databaseFacade, CancellationToken cancellationToken = default)
        => await GetMigrator(databaseFacade).GetAppliedMigrationsAsync(cancellationToken);

    public static async Task<IEnumerable<string>> GetPendingStorageMigrationsAsync(this DatabaseFacade databaseFacade, CancellationToken cancellationToken = default)
        => await GetMigrator(databaseFacade).GetPendingMigrationsAsync(cancellationToken);

    private static IStorageMigrator GetMigrator(DatabaseFacade databaseFacade)
    {
        ArgumentNullException.ThrowIfNull(databaseFacade);

        return ((IInfrastructure<IServiceProvider>)databaseFacade).Instance.GetService<IStorageMigrator>()
            ?? throw new InvalidOperationException("Storage migrations require a context that is configured with UseTableStorage(...) or UseBlobStorage(...).");
    }
}