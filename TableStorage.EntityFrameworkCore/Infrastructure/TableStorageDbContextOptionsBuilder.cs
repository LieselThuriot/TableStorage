using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public class TableStorageDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
{
    public virtual TableStorageDbContextOptionsBuilder ConfigureTables(Action<TableOptions> configureTables)
    {
        optionsBuilder.UseTableStorage(configureTables);
        return this;
    }

    /// <summary>
    /// Sets the assembly that contains the migrations. Defaults to the assembly of the context.
    /// </summary>
    public virtual TableStorageDbContextOptionsBuilder MigrationsAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return WithOption(extension => extension.WithMigrationsAssembly(assembly));
    }

    /// <inheritdoc cref="MigrationsAssembly(Assembly)"/>
    public virtual TableStorageDbContextOptionsBuilder MigrationsAssembly(string assemblyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        return WithOption(extension => extension.WithMigrationsAssembly(assemblyName));
    }

    /// <summary>
    /// Sets the name of the table that stores the applied migrations.
    /// </summary>
    public virtual TableStorageDbContextOptionsBuilder MigrationsHistoryTable(string tableName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        if (tableName.Length is < 3 or > 63 || !char.IsAsciiLetter(tableName[0]) || !tableName.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException(
                $"'{tableName}' isn't a valid Azure Table name. Use 3 to 63 alphanumeric characters, starting with a letter.",
                nameof(tableName));
        }

        return WithOption(extension => extension.WithMigrationsHistoryTableName(tableName));
    }

    /// <summary>
    /// Sets how long to wait for another process that is migrating.
    /// </summary>
    public virtual TableStorageDbContextOptionsBuilder MigrationLockTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        return WithOption(extension => extension.WithMigrationLockTimeout(timeout));
    }

    /// <summary>
    /// Disables the lock that prevents multiple processes from migrating at the same time.
    /// </summary>
    public virtual TableStorageDbContextOptionsBuilder DisableMigrationLock()
        => WithOption(extension => extension.WithMigrationLockEnabled(false));

    private TableStorageDbContextOptionsBuilder WithOption(Func<TableStorageOptionsExtension, TableStorageOptionsExtension> configure)
    {
        TableStorageOptionsExtension extension = optionsBuilder.Options.FindExtension<TableStorageOptionsExtension>() ?? new();
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(configure(extension));
        return this;
    }
}