using Microsoft.EntityFrameworkCore;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class StandardTestDbContext(DbContextOptions<StandardTestDbContext> options) : DbContext(options)
{
    public DbSet<EfStandardEntity> StandardEntities => Set<EfStandardEntity>();
    public DbSet<EfEntityWithIdProperty> EntitiesWithId => Set<EfEntityWithIdProperty>();
    public DbSet<EfAliasedKeyEntity> AliasedEntities => Set<EfAliasedKeyEntity>();
    public DbSet<EfTrackedEntity> TrackedEntities => Set<EfTrackedEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfStandardEntity>();
    }
}

public sealed class CustomTableNameDbContext(DbContextOptions<CustomTableNameDbContext> options) : DbContext(options)
{
    public DbSet<EfStandardEntity> StandardEntities => Set<EfStandardEntity>();
    public DbSet<EfTrackedEntity> TrackedEntities => Set<EfTrackedEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfStandardEntity>().ToTableStorage("CustomStandardTable");
        modelBuilder.Entity(typeof(EfTrackedEntity)).ToTableStorage("CustomTrackedTable");
    }
}

public sealed class NoDbSetDbContext(DbContextOptions<NoDbSetDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfStandardEntity>();
    }
}

public sealed class PlainPocoDbContext(DbContextOptions<PlainPocoDbContext> options) : DbContext(options)
{
    public DbSet<EfPlainPocoEntity> PlainEntities => Set<EfPlainPocoEntity>();
}

public sealed class DisabledTablesDbContext(DbContextOptions<DisabledTablesDbContext> options) : DbContext(options)
{
    public DbSet<EfDisabledTablesEntity> DisabledEntities => Set<EfDisabledTablesEntity>();
}

public sealed class WrongKeyDbContext(DbContextOptions<WrongKeyDbContext> options) : DbContext(options)
{
    public DbSet<EfStandardEntity> StandardEntities => Set<EfStandardEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfStandardEntity>().HasKey(e => e.Name);
    }
}

public sealed class ConversionDbContext(DbContextOptions<ConversionDbContext> options) : DbContext(options)
{
    public DbSet<EfConvertedEntity> ConvertedEntities => Set<EfConvertedEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfConvertedEntity>(entity =>
        {
            entity.Property(e => e.Status).HasConversion<string>();
            entity.Property(e => e.OptionalStatus).HasConversion<int>();
            entity.Property(e => e.Price).HasConversion<double>();
            entity.Property(e => e.Discount).HasConversion<string>();
        });
    }
}

public sealed class DualPurposeDbContext(DbContextOptions<DualPurposeDbContext> options) : DbContext(options)
{
    public DbSet<EfDualPurposeEntity> DualEntities => Set<EfDualPurposeEntity>();
}

public sealed class TableAttributeDbContext(DbContextOptions<TableAttributeDbContext> options) : DbContext(options)
{
    public DbSet<EfClassTableStorageEntity> ClassAttrTables => Set<EfClassTableStorageEntity>();

    public DbSet<EfClassDataAnnotationTableEntity> DataAnnotationTables => Set<EfClassDataAnnotationTableEntity>();

    [TableStorage("PropOverrideTable")]
    public DbSet<EfClassTableOverriddenByBlobPropEntity> PropOverrideTables => Set<EfClassTableOverriddenByBlobPropEntity>();

    [TableStorage]
    public DbSet<EfStandardEntity> DefaultNamedTables => Set<EfStandardEntity>();
}

public sealed class MixedAttributeDbContext(DbContextOptions<MixedAttributeDbContext> options) : DbContext(options)
{
    public DbSet<EfDualPurposeEntity> DefaultTableEntities => Set<EfDualPurposeEntity>();

    [TableStorage("PropCustomTable")]
    public DbSet<EfStandardEntity> PropCustomTables => Set<EfStandardEntity>();

    public DbSet<EfClassDataAnnotationTableEntity> DataAnnotationTables => Set<EfClassDataAnnotationTableEntity>();

    public DbSet<EfClassBlobDefaultEntity> ClassBlobDefaults => Set<EfClassBlobDefaultEntity>();

    public DbSet<EfClassBlobNamedEntity> ClassBlobNamed => Set<EfClassBlobNamedEntity>();

    public DbSet<EfClassAppendBlobDefaultEntity> ClassAppendDefaults => Set<EfClassAppendBlobDefaultEntity>();

    public DbSet<EfClassAppendBlobNamedEntity> ClassAppendNamed => Set<EfClassAppendBlobNamedEntity>();

    [BlobContainer]
    public DbSet<EfPropBlobDefaultEntity> PropBlobDefaults => Set<EfPropBlobDefaultEntity>();

    [BlobContainer("prop-custom-blob")]
    public DbSet<EfPropBlobNamedEntity> PropBlobNamed => Set<EfPropBlobNamedEntity>();

    [AppendBlobContainer]
    public DbSet<EfPropAppendBlobDefaultEntity> PropAppendDefaults => Set<EfPropAppendBlobDefaultEntity>();

    [AppendBlobContainer("prop-custom-append")]
    public DbSet<EfPropAppendBlobNamedEntity> PropAppendNamed => Set<EfPropAppendBlobNamedEntity>();

    [BlobContainer("prop-beats-class-table")]
    public DbSet<EfClassTableOverriddenByBlobPropEntity> BlobPropOverClassTable => Set<EfClassTableOverriddenByBlobPropEntity>();

    [TableStorage("PropBeatsClassBlob")]
    public DbSet<EfClassBlobOverriddenByTablePropEntity> TablePropOverClassBlob => Set<EfClassBlobOverriddenByTablePropEntity>();
}

public sealed class FluentOverridesAttributesDbContext(DbContextOptions<FluentOverridesAttributesDbContext> options) : DbContext(options)
{
    [BlobContainer("attr-blob")]
    public DbSet<EfClassBlobNamedEntity> BlobOverriddenToTable => Set<EfClassBlobNamedEntity>();

    [TableStorage("AttrTable")]
    public DbSet<EfClassTableStorageEntity> TableOverriddenToBlob => Set<EfClassTableStorageEntity>();

    [BlobContainer("attr-blob-2")]
    public DbSet<EfPropBlobDefaultEntity> BlobOverriddenToAppend => Set<EfPropBlobDefaultEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfClassBlobNamedEntity>().ToTableStorage("FluentTable");
        modelBuilder.Entity<EfClassTableStorageEntity>().ToBlobContainer("fluent-blob");
        modelBuilder.Entity<EfPropBlobDefaultEntity>().ToAppendBlobContainer("fluent-append");
    }
}

public sealed class TphDefaultDiscriminatorDbContext(DbContextOptions<TphDefaultDiscriminatorDbContext> options) : DbContext(options)
{
    public DbSet<EfTphBaseRecord> SharedRecords => Set<EfTphBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphCustomer>();
        modelBuilder.Entity<EfTphOrder>();
    }
}

public sealed class TphCustomShadowDiscriminatorDbContext(DbContextOptions<TphCustomShadowDiscriminatorDbContext> options) : DbContext(options)
{
    public DbSet<EfTphBaseRecord> SharedRecords => Set<EfTphBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphBaseRecord>()
            .HasDiscriminator<string>("Kind")
            .HasValue<EfTphCustomer>("C")
            .HasValue<EfTphOrder>("O");
    }
}

public sealed class TphPartitionKeyDiscriminatorDbContext(DbContextOptions<TphPartitionKeyDiscriminatorDbContext> options) : DbContext(options)
{
    public DbSet<EfTphBaseRecord> SharedRecords => Set<EfTphBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphBaseRecord>()
            .HasDiscriminator(x => x.PartitionKey)
            .HasValue<EfTphCustomer>(nameof(EfTphCustomer))
            .HasValue<EfTphOrder>(nameof(EfTphOrder));
    }
}

public sealed class TphInvalidDerivedDbContext(DbContextOptions<TphInvalidDerivedDbContext> options) : DbContext(options)
{
    public DbSet<EfTphBaseRecord> SharedRecords => Set<EfTphBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphCustomer>();
        modelBuilder.Entity<EfTphUnattributedDerived>();
    }
}

public sealed class TphAliasedKeysDbContext(DbContextOptions<TphAliasedKeysDbContext> options) : DbContext(options)
{
    public DbSet<EfTphAliasedBaseRecord> AliasedRecords => Set<EfTphAliasedBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphAliasedCustomer>();
        modelBuilder.Entity<EfTphAliasedOrder>();
    }
}

public sealed class TphConflictingKeysDbContext(DbContextOptions<TphConflictingKeysDbContext> options) : DbContext(options)
{
    public DbSet<EfTphAliasedBaseRecord> AliasedRecords => Set<EfTphAliasedBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphAliasedCustomer>();
        modelBuilder.Entity<EfTphConflictingKeyOrder>();
    }
}

public sealed class TphClassAttributesDbContext(DbContextOptions<TphClassAttributesDbContext> options) : DbContext(options)
{
    public DbSet<EfTphClassAttrBaseRecord> ClassRecords => Set<EfTphClassAttrBaseRecord>();
    public DbSet<EfTphRowKeyAttrBaseRecord> RowKeyRecords => Set<EfTphRowKeyAttrBaseRecord>();
    public DbSet<EfTphPartitionKeyAttrBaseRecord> PartitionKeyRecords => Set<EfTphPartitionKeyAttrBaseRecord>();
    public DbSet<EfTphCustomColAttrBaseRecord> CustomColRecords => Set<EfTphCustomColAttrBaseRecord>();
}

public sealed class TphDbSetAttributesDbContext(DbContextOptions<TphDbSetAttributesDbContext> options) : DbContext(options)
{
    [TableDiscriminator(TableDiscriminatorMode.DollarType)]
    [TableDerivedType<EfTphCustomer>]
    [TableDerivedType(typeof(EfTphOrder), "dbset-order")]
    public DbSet<EfTphBaseRecord> DollarTypeRecords => Set<EfTphBaseRecord>();

    [TableDiscriminator("DbSetKind")]
    [TableDerivedType<EfTphCustomColAttrCustomer>("PropC")]
    public DbSet<EfTphCustomColAttrBaseRecord> OverriddenRecords => Set<EfTphCustomColAttrBaseRecord>();

    [TableDiscriminator(TableDiscriminatorMode.RowKey)]
    [TableDerivedType<EfTphAliasedCustomer>("CUST")]
    [TableDerivedType<EfTphAliasedOrder>("ORD")]
    public DbSet<EfTphAliasedBaseRecord> AliasedRowKeyRecords => Set<EfTphAliasedBaseRecord>();
}

public sealed class TphFluentOverridesAttributesDbContext(DbContextOptions<TphFluentOverridesAttributesDbContext> options) : DbContext(options)
{
    [TableDiscriminator("PropKind")]
    [TableDerivedType<EfTphCustomColAttrCustomer>("PropC")]
    [TableDerivedType<EfTphCustomColAttrOrder>("PropO")]
    public DbSet<EfTphCustomColAttrBaseRecord> Records => Set<EfTphCustomColAttrBaseRecord>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<EfTphCustomColAttrBaseRecord>()
            .HasDiscriminator<string>("FluentKind")
            .HasValue<EfTphCustomColAttrCustomer>("FluentC");
    }
}

public sealed class TphInvalidClassDerivedAttrDbContext(DbContextOptions<TphInvalidClassDerivedAttrDbContext> options) : DbContext(options)
{
    public DbSet<EfTphInvalidDerivedAttrBaseRecord> Records => Set<EfTphInvalidDerivedAttrBaseRecord>();
}

public sealed class TphSelfDerivedAttrDbContext(DbContextOptions<TphSelfDerivedAttrDbContext> options) : DbContext(options)
{
    public DbSet<EfTphSelfDerivedAttrBaseRecord> Records => Set<EfTphSelfDerivedAttrBaseRecord>();
}

public sealed class TphInvalidDbSetDerivedAttrDbContext(DbContextOptions<TphInvalidDbSetDerivedAttrDbContext> options) : DbContext(options)
{
    [TableDerivedType<EfStandardEntity>]
    public DbSet<EfTphBaseRecord> Records => Set<EfTphBaseRecord>();
}