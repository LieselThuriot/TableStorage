using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace Microsoft.EntityFrameworkCore;

public static class BlobStorageDbContextOptionsExtensions
{
    public static DbContextOptionsBuilder UseBlobStorage(
        this DbContextOptionsBuilder optionsBuilder,
        string connectionString,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentException.ThrowIfNullOrEmpty(connectionString);

        var extension = GetExtension(optionsBuilder).WithConnectionString(connectionString);
        return ApplyExtension(optionsBuilder, extension, configureBlobs, blobStorageOptionsAction);
    }

    public static DbContextOptionsBuilder UseBlobStorage(
        this DbContextOptionsBuilder optionsBuilder,
        BlobServiceClient serviceClient,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);
        ArgumentNullException.ThrowIfNull(serviceClient);

        var extension = GetExtension(optionsBuilder).WithServiceClient(serviceClient);
        return ApplyExtension(optionsBuilder, extension, configureBlobs, blobStorageOptionsAction);
    }

    public static DbContextOptionsBuilder UseBlobStorage(
        this DbContextOptionsBuilder optionsBuilder,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
    {
        ArgumentNullException.ThrowIfNull(optionsBuilder);

        var extension = GetExtension(optionsBuilder);
        return ApplyExtension(optionsBuilder, extension, configureBlobs, blobStorageOptionsAction);
    }

    public static DbContextOptionsBuilder<TContext> UseBlobStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        string connectionString,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseBlobStorage(connectionString, configureBlobs, blobStorageOptionsAction);
        return optionsBuilder;
    }

    public static DbContextOptionsBuilder<TContext> UseBlobStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        BlobServiceClient serviceClient,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseBlobStorage(serviceClient, configureBlobs, blobStorageOptionsAction);
        return optionsBuilder;
    }

    public static DbContextOptionsBuilder<TContext> UseBlobStorage<TContext>(
        this DbContextOptionsBuilder<TContext> optionsBuilder,
        Action<BlobOptions>? configureBlobs = null,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction = null)
        where TContext : DbContext
    {
        ((DbContextOptionsBuilder)optionsBuilder).UseBlobStorage(configureBlobs, blobStorageOptionsAction);
        return optionsBuilder;
    }

    private static BlobStorageOptionsExtension GetExtension(DbContextOptionsBuilder optionsBuilder)
        => optionsBuilder.Options.FindExtension<BlobStorageOptionsExtension>() ?? new BlobStorageOptionsExtension();

    private static DbContextOptionsBuilder ApplyExtension(
        DbContextOptionsBuilder optionsBuilder,
        BlobStorageOptionsExtension extension,
        Action<BlobOptions>? configureBlobs,
        Action<BlobStorageDbContextOptionsBuilder>? blobStorageOptionsAction)
    {
        if (configureBlobs is not null)
        {
            extension = extension.WithConfigureBlobs(configureBlobs);
        }

        var infrastructure = (IDbContextOptionsBuilderInfrastructure)optionsBuilder;
        infrastructure.AddOrUpdateExtension(extension);

#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore options extension shared with the companion Blobs provider.
        if (optionsBuilder.Options.FindExtension<TableStorageOptionsExtension>() is null)
        {
            infrastructure.AddOrUpdateExtension(new TableStorageOptionsExtension());
        }
#pragma warning restore EF1001

        blobStorageOptionsAction?.Invoke(new BlobStorageDbContextOptionsBuilder(optionsBuilder));
        return optionsBuilder;
    }
}
