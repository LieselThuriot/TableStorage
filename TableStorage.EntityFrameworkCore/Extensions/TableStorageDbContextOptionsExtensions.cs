using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageDbContextOptionsExtensions
{
    public static DbContextOptionsBuilder UseTableStorage(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentException.ThrowIfNullOrEmpty(connectionString);

        var extension = GetExtension(optionsBuilder).WithConnectionString(connectionString);
        return ApplyExtension(optionsBuilder, extension, configureTables, tableStorageOptionsAction);
    }

    public static DbContextOptionsBuilder UseTableStorage(
        this DbContextOptionsBuilder optionsBuilder,
        TableServiceClient serviceClient,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(serviceClient);

        var extension = GetExtension(optionsBuilder).WithServiceClient(serviceClient);
        return ApplyExtension(optionsBuilder, extension, configureTables, tableStorageOptionsAction);
    }

    public static DbContextOptionsBuilder UseTableStorage(
        this DbContextOptionsBuilder optionsBuilder,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        var extension = GetExtension(optionsBuilder);
        return ApplyExtension(optionsBuilder, extension, configureTables, tableStorageOptionsAction);
    }

    public static DbContextOptionsBuilder<TContext> UseTableStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        string connectionString,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseTableStorage(connectionString, configureTables, tableStorageOptionsAction);
        return optionsBuilder;
    }

    public static DbContextOptionsBuilder<TContext> UseTableStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        TableServiceClient serviceClient,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseTableStorage(serviceClient, configureTables, tableStorageOptionsAction);
        return optionsBuilder;
    }

    public static DbContextOptionsBuilder<TContext> UseTableStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        Action<TableOptions>? configureTables = null,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseTableStorage(configureTables, tableStorageOptionsAction);
        return optionsBuilder;
    }

    private static TableStorageOptionsExtension GetExtension(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.Options.FindExtension<TableStorageOptionsExtension>() ?? new TableStorageOptionsExtension();

    private static DbContextOptionsBuilder ApplyExtension(
        DbContextOptionsBuilder optionsBuilder,
        TableStorageOptionsExtension extension,
        Action<TableOptions>? configureTables,
        Action<TableStorageDbContextOptionsBuilder>? tableStorageOptionsAction)
    {
        extension = extension.WithExplicitTableStorageConfiguration();

        if (configureTables is not null)
        {
            extension = extension.WithConfigureTables(configureTables);
        }

        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(extension);
        tableStorageOptionsAction?.Invoke(new TableStorageDbContextOptionsBuilder(optionsBuilder));
        return optionsBuilder;
    }
}
