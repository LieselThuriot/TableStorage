using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TableStorage.EntityFrameworkCore.Diagnostics;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Storage;

namespace Microsoft.Extensions.DependencyInjection;

public static class TableStorageServiceCollectionExtensions
{
    public static IServiceCollection AddEntityFrameworkTableStorage(this IServiceCollection serviceCollection)
    {
        ArgumentNullException.ThrowIfNull(serviceCollection);

        new EntityFrameworkTableStorageServicesBuilder(serviceCollection)
            .TryAdd<IDatabaseProvider, DatabaseProvider<TableStorageOptionsExtension>>()
            .TryAdd<LoggingDefinitions, TableStorageLoggingDefinitions>()
            .TryAdd<IDatabase, TableStorageDatabase>()
            .TryAdd<IDatabaseCreator, TableStorageDatabaseCreator>()
            .TryAdd<IDbContextTransactionManager, TableStorageTransactionManager>()
            .TryAdd<ITypeMappingSource, TableStorageTypeMappingSource>()
            .TryAdd<IProviderConventionSetBuilder, TableStorageConventionSetBuilder>()
            .TryAdd<IModelValidator, TableStorageModelValidator>()
            .TryAdd<IQueryContextFactory, TableStorageQueryContextFactory>()
            .TryAdd<IQueryableMethodTranslatingExpressionVisitorFactory, TableStorageQueryableMethodTranslatingExpressionVisitorFactory>()
            .TryAdd<IShapedQueryCompilingExpressionVisitorFactory, TableStorageShapedQueryCompilingExpressionVisitorFactory>()
            .TryAddCoreServices();

        serviceCollection.TryAddScoped<TableStorageClientProvider>();
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Singleton<IStorageModelValidator, TableStorageEntityTypeValidator>());
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IStorageBackend, TableStorageBackend>());

        serviceCollection.TryAddScoped<IStorageMigrationsAssembly, StorageMigrationsAssembly>();
        serviceCollection.TryAddScoped<IStorageMigrator, StorageMigrator>();
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IStorageMigrationHistoryRepository, TableStorageMigrationHistoryRepository>());
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IStorageMigrationOperationExecutor, CustomMigrationOperationExecutor>());
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IStorageMigrationOperationExecutor, TableStorageMigrationOperationExecutor>());

        return serviceCollection;
    }
}
