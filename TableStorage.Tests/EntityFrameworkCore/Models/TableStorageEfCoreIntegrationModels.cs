using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public enum IntegrationStatus
{
    Draft,
    Published,
    Archived
}

[TableSet]
public partial class IntegrationItem
{
    public string? Name { get; set; }
    public int Quantity { get; set; }
    public bool IsActive { get; set; }

    [NotMapped]
    public string ComputedLabel
    {
        get => $"{Name}:{Quantity}";
        set
        {
        }
    }
}

[TableSet(TrackChanges = true)]
public partial class IntegrationTrackedItem
{
    public partial string? Title { get; set; }
    public partial int Views { get; set; }
}

[TableSet(PartitionKey = nameof(CustomPk), RowKey = nameof(CustomRk))]
public partial class IntegrationAliasedItem
{
    public string? Description { get; set; }
}

[TableSet]
public partial class IntegrationConvertedItem
{
    public IntegrationStatus Status { get; set; }
    public decimal Price { get; set; }
}

public sealed record IntegrationItemSummary(string RowKey, string? Name);

public sealed class IntegrationDbContext(DbContextOptions options, string tableSuffix) : DbContext(options)
{
    public string TableSuffix { get; } = tableSuffix;

    public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

    public DbSet<IntegrationAliasedItem> AliasedItems => Set<IntegrationAliasedItem>();

    public DbSet<IntegrationConvertedItem> ConvertedItems => Set<IntegrationConvertedItem>();

    public DbSet<IntegrationTrackedItem> TrackedItems => Set<IntegrationTrackedItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
        modelBuilder.Entity<IntegrationAliasedItem>().ToTableStorage(AliasedTableName);
        modelBuilder.Entity<IntegrationConvertedItem>(entity =>
        {
            entity.ToTableStorage(ConvertedTableName);
            entity.Property(e => e.Status).HasConversion<string>();
            entity.Property(e => e.Price).HasConversion<double>();
        });
        modelBuilder.Entity<IntegrationTrackedItem>().ToTableStorage(TrackedTableName);
    }

    public string ItemsTableName => $"ItgItems{TableSuffix}";

    public string AliasedTableName => $"ItgAliased{TableSuffix}";

    public string ConvertedTableName => $"ItgConverted{TableSuffix}";

    public string TrackedTableName => $"ItgTracked{TableSuffix}";
}

public sealed class IntegrationDiDbContext(DbContextOptions<IntegrationDiDbContext> options) : DbContext(options)
{
    public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<IntegrationItem>().ToTableStorage(TableName);

    public static string TableName { get; } = $"ItgDi{Guid.NewGuid():N}"[..24];
}

/// <summary>
/// Gives each test suffix its own EF model so the same context type can map to per-test table names.
/// </summary>
public sealed class IntegrationModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime)
        => (base.Create(context, designTime), (context as IntegrationDbContext)?.TableSuffix ?? string.Empty);
}