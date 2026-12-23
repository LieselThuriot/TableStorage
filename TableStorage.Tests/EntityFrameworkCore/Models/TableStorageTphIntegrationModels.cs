using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore;

namespace TableStorage.Tests.EntityFrameworkCore;

public abstract class TphBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphCustomer : TphBaseRecord
{
    public string? Name { get; set; }
    public int Credit { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphOrder : TphBaseRecord
{
    public double Total { get; set; }
    public int Items { get; set; }
}

[TableSet(TrackChanges = true, PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphTrackedNote : TphBaseRecord
{
    public partial string? Text { get; set; }
}

public abstract class TphKeyedBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphKeyedCustomer : TphKeyedBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphKeyedOrder : TphKeyedBaseRecord
{
    public double Total { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<TphRowKeyProfile>("PROFILE")]
[TableDerivedType<TphRowKeySettings>("SETTINGS")]
public abstract class TphRowKeyBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? UpdatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphRowKeyProfile : TphRowKeyBaseRecord
{
    public string? DisplayName { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphRowKeySettings : TphRowKeyBaseRecord
{
    public bool DarkMode { get; set; }
}

public abstract class TphPropAttrBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphPropAttrCustomer : TphPropAttrBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class TphPropAttrOrder : TphPropAttrBaseRecord
{
    public double Total { get; set; }
}

public sealed class TphAttributeOnlyDbContext(DbContextOptions<TphAttributeOnlyDbContext> options) : DbContext(options)
{
    public DbSet<TphRowKeyBaseRecord> RowKeyAttrRecords => Set<TphRowKeyBaseRecord>();

    [TableDerivedType<TphPropAttrCustomer>("cust-v1")]
    [TableDerivedType<TphPropAttrOrder>("ord-v1")]
    public DbSet<TphPropAttrBaseRecord> PropAttrRecords => Set<TphPropAttrBaseRecord>();
}

public sealed class TphDbContext(DbContextOptions options, string tableSuffix) : DbContext(options)
{
    public string TableSuffix { get; } = tableSuffix;

    public DbSet<TphBaseRecord> Records => Set<TphBaseRecord>();

    public DbSet<TphCustomer> Customers => Set<TphCustomer>();

    public DbSet<TphOrder> Orders => Set<TphOrder>();

    public DbSet<TphTrackedNote> TrackedNotes => Set<TphTrackedNote>();

    public DbSet<TphKeyedBaseRecord> KeyedRecords => Set<TphKeyedBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<TphBaseRecord>().ToTableStorage(RecordsTableName);

        modelBuilder.Entity<TphKeyedBaseRecord>()
            .HasDiscriminator(x => x.PartitionKey)
            .HasValue<TphKeyedCustomer>(nameof(TphKeyedCustomer))
            .HasValue<TphKeyedOrder>(nameof(TphKeyedOrder));
        modelBuilder.Entity<TphKeyedBaseRecord>().ToTableStorage(KeyedTableName);
    }

    public string RecordsTableName => $"TphRecords{TableSuffix}";

    public string KeyedTableName => $"TphKeyed{TableSuffix}";
}

/// <summary>
/// Gives each test suffix its own EF model so the same context type can map to per-test table names.
/// </summary>
public sealed class TphModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime)
        => (base.Create(context, designTime), (context as TphDbContext)?.TableSuffix ?? string.Empty);
}