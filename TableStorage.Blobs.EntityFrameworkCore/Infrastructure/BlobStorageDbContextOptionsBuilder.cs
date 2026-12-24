using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore options extension shared with the companion Blobs provider.

namespace TableStorage.Blobs.EntityFrameworkCore.Infrastructure;

public class BlobStorageDbContextOptionsBuilder(DbContextOptionsBuilder optionsBuilder)
{
    public virtual BlobStorageDbContextOptionsBuilder ConfigureBlobs(Action<BlobOptions> configureBlobs)
    {
        ArgumentNullException.ThrowIfNull(configureBlobs);

        return WithBlobOption(extension => extension.WithConfigureBlobs(configureBlobs));
    }

    /// <summary>
    /// Sets the assembly that contains the migrations. Defaults to the assembly of the context.
    /// </summary>
    public virtual BlobStorageDbContextOptionsBuilder MigrationsAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);

        return WithTableOption(extension => extension.WithMigrationsAssembly(assembly));
    }

    /// <inheritdoc cref="MigrationsAssembly(Assembly)"/>
    public virtual BlobStorageDbContextOptionsBuilder MigrationsAssembly(string assemblyName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(assemblyName);

        return WithTableOption(extension => extension.WithMigrationsAssembly(assemblyName));
    }

    /// <summary>
    /// Sets the name of the container that stores the applied migrations.
    /// </summary>
    public virtual BlobStorageDbContextOptionsBuilder MigrationsHistoryContainer(string containerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        if (!IsValidContainerName(containerName))
        {
            throw new ArgumentException(
                $"'{containerName}' isn't a valid Azure Blob container name. Use 3 to 63 lowercase alphanumeric characters or single hyphens, starting and ending with a letter or digit.",
                nameof(containerName));
        }

        return WithBlobOption(extension => extension.WithMigrationsHistoryContainerName(containerName));
    }

    /// <summary>
    /// Sets how long to wait for another process that is migrating.
    /// </summary>
    public virtual BlobStorageDbContextOptionsBuilder MigrationLockTimeout(TimeSpan timeout)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(timeout, TimeSpan.Zero);

        return WithTableOption(extension => extension.WithMigrationLockTimeout(timeout));
    }

    /// <summary>
    /// Disables the lock that prevents multiple processes from migrating at the same time.
    /// </summary>
    public virtual BlobStorageDbContextOptionsBuilder DisableMigrationLock()
        => WithTableOption(extension => extension.WithMigrationLockEnabled(false));

    private static bool IsValidContainerName(string containerName)
    {
        if (containerName.Length is < 3 or > 63
            || !IsLowerAsciiLetterOrDigit(containerName[0])
            || !IsLowerAsciiLetterOrDigit(containerName[^1])
            || containerName.Contains("--", StringComparison.Ordinal))
        {
            return false;
        }

        foreach (char ch in containerName)
        {
            if (ch != '-' && !IsLowerAsciiLetterOrDigit(ch))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsLowerAsciiLetterOrDigit(char ch)
        => char.IsAsciiLetterLower(ch) || char.IsAsciiDigit(ch);

    private BlobStorageDbContextOptionsBuilder WithBlobOption(Func<BlobStorageOptionsExtension, BlobStorageOptionsExtension> configure)
    {
        BlobStorageOptionsExtension extension = optionsBuilder.Options.FindExtension<BlobStorageOptionsExtension>() ?? new();
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(configure(extension));
        return this;
    }

    private BlobStorageDbContextOptionsBuilder WithTableOption(Func<TableStorageOptionsExtension, TableStorageOptionsExtension> configure)
    {
        TableStorageOptionsExtension extension = optionsBuilder.Options.FindExtension<TableStorageOptionsExtension>() ?? new();
        ((IDbContextOptionsBuilderInfrastructure)optionsBuilder).AddOrUpdateExtension(configure(extension));
        return this;
    }
}
