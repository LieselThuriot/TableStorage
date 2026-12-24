using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage;

namespace TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;

public class BlobStorageOptionsExtension : IDbContextOptionsExtension
{
    public const string DefaultMigrationsHistoryContainerName = "ef-migrations-history";

    private DbContextOptionsExtensionInfo? _info;

    public BlobStorageOptionsExtension()
    {
    }

    protected BlobStorageOptionsExtension(BlobStorageOptionsExtension copyFrom)
    {
        ConnectionString = copyFrom.ConnectionString;
        ServiceClient = copyFrom.ServiceClient;
        ConfigureBlobs = copyFrom.ConfigureBlobs;
        MigrationsHistoryContainerName = copyFrom.MigrationsHistoryContainerName;
    }

    public virtual string? ConnectionString { get; private set; }

    public virtual BlobServiceClient? ServiceClient { get; private set; }

    public virtual Action<BlobOptions>? ConfigureBlobs { get; private set; }

    public virtual string MigrationsHistoryContainerName { get; private set; } = DefaultMigrationsHistoryContainerName;

    public virtual DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

    public virtual BlobStorageOptionsExtension WithConnectionString(string connectionString)
    {
        var clone = Clone();
        clone.ConnectionString = connectionString;
        clone.ServiceClient = null;
        return clone;
    }

    public virtual BlobStorageOptionsExtension WithServiceClient(BlobServiceClient serviceClient)
    {
        var clone = Clone();
        clone.ServiceClient = serviceClient;
        clone.ConnectionString = null;
        return clone;
    }

    public virtual BlobStorageOptionsExtension WithConfigureBlobs(Action<BlobOptions>? configureBlobs)
    {
        var clone = Clone();
        if (configureBlobs is null)
        {
            clone.ConfigureBlobs = null;
        }
        else
        {
            clone.ConfigureBlobs = ConfigureBlobs is null ? configureBlobs : ConfigureBlobs + configureBlobs;
        }

        return clone;
    }

    public virtual BlobStorageOptionsExtension WithMigrationsHistoryContainerName(string containerName)
    {
        var clone = Clone();
        clone.MigrationsHistoryContainerName = containerName;
        return clone;
    }

    public virtual BlobOptions CreateBlobOptions()
    {
        var blobOptions = new BlobOptions();
        blobOptions.EnableCompilationAtRuntime();
        ConfigureBlobs?.Invoke(blobOptions);
        BlobStorageSetup.EnsureDefaultSerializer(blobOptions);
        return blobOptions;
    }

    public virtual void ApplyServices(IServiceCollection services)
        => services.AddEntityFrameworkBlobStorage();

    public virtual void Validate(IDbContextOptions options)
    {
        if (ConnectionString is not null && ServiceClient is not null)
        {
            throw new InvalidOperationException("Only one of a connection string or a BlobServiceClient can be configured for BlobStorage.");
        }
    }

    public virtual void ApplyDefaults(IDbContextOptions options)
    {
    }

    protected virtual BlobStorageOptionsExtension Clone() => new(this);

    private sealed class ExtensionInfo(BlobStorageOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        private new BlobStorageOptionsExtension Extension => (BlobStorageOptionsExtension)base.Extension;

        public override bool IsDatabaseProvider => false;

        public override string LogFragment => "using BlobStorage ";

        public override int GetServiceProviderHashCode() => 0;

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            debugInfo["BlobStorage:Provider"] = "1";
            debugInfo["BlobStorage:MigrationsHistoryContainerName"] = Extension.MigrationsHistoryContainerName;
        }
    }
}
