using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace TableStorage.EntityFrameworkCore.Infrastructure.Internal;

public class TableStorageOptionsExtension : IDbContextOptionsExtension
{
    private DbContextOptionsExtensionInfo? _info;

    public TableStorageOptionsExtension()
    {
    }

    protected TableStorageOptionsExtension(TableStorageOptionsExtension copyFrom)
    {
        ConnectionString = copyFrom.ConnectionString;
        ServiceClient = copyFrom.ServiceClient;
        ConfigureTables = copyFrom.ConfigureTables;
        IsTableStorageExplicitlyConfigured = copyFrom.IsTableStorageExplicitlyConfigured;
    }

    public virtual string? ConnectionString { get; private set; }

    public virtual TableServiceClient? ServiceClient { get; private set; }

    public virtual Action<TableOptions>? ConfigureTables { get; private set; }

    public virtual bool IsTableStorageExplicitlyConfigured { get; private set; }

    public virtual DbContextOptionsExtensionInfo Info => _info ??= new ExtensionInfo(this);

    public virtual TableStorageOptionsExtension WithExplicitTableStorageConfiguration()
    {
        var clone = Clone();
        clone.IsTableStorageExplicitlyConfigured = true;
        return clone;
    }

    public virtual TableStorageOptionsExtension WithConnectionString(string connectionString)
    {
        var clone = Clone();
        clone.ConnectionString = connectionString;
        clone.ServiceClient = null;
        return clone;
    }

    public virtual TableStorageOptionsExtension WithServiceClient(TableServiceClient serviceClient)
    {
        var clone = Clone();
        clone.ServiceClient = serviceClient;
        clone.ConnectionString = null;
        return clone;
    }

    public virtual TableStorageOptionsExtension WithConfigureTables(Action<TableOptions>? configureTables)
    {
        var clone = Clone();
        if (configureTables is null)
        {
            clone.ConfigureTables = null;
        }
        else
        {
            clone.ConfigureTables = ConfigureTables is null ? configureTables : ConfigureTables + configureTables;
        }

        return clone;
    }

    public virtual TableOptions CreateTableOptions()
    {
        var tableOptions = new TableOptions();
        ConfigureTables?.Invoke(tableOptions);
        return tableOptions;
    }

    public virtual void ApplyServices(IServiceCollection services)
        => services.AddEntityFrameworkTableStorage();

    public virtual void Validate(IDbContextOptions options)
    {
        if (ConnectionString is not null && ServiceClient is not null)
        {
            throw new InvalidOperationException("Only one of a connection string or a TableServiceClient can be configured for TableStorage.");
        }
    }

    public virtual void ApplyDefaults(IDbContextOptions options)
    {
    }

    protected virtual TableStorageOptionsExtension Clone() => new(this);

    private sealed class ExtensionInfo(TableStorageOptionsExtension extension) : DbContextOptionsExtensionInfo(extension)
    {
        private new TableStorageOptionsExtension Extension => (TableStorageOptionsExtension)base.Extension;

        public override bool IsDatabaseProvider => true;

        public override string LogFragment => "using TableStorage ";

        public override int GetServiceProviderHashCode()
            => Extension.IsTableStorageExplicitlyConfigured.GetHashCode();

        public override bool ShouldUseSameServiceProvider(DbContextOptionsExtensionInfo other)
            => other is ExtensionInfo otherInfo
                && Extension.IsTableStorageExplicitlyConfigured == otherInfo.Extension.IsTableStorageExplicitlyConfigured;

        public override void PopulateDebugInfo(IDictionary<string, string> debugInfo)
        {
            debugInfo["TableStorage:Provider"] = "1";
            debugInfo["TableStorage:ExplicitlyConfigured"] = Extension.IsTableStorageExplicitlyConfigured ? "1" : "0";
        }
    }
}
