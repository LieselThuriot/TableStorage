using System.ComponentModel.DataAnnotations.Schema;
using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.Tests.EntityFrameworkCore;

public enum EfOrderStatus
{
    Pending,
    Shipped,
    Delivered
}

[TableSet]
public partial class EfStandardEntity
{
    public string? Name { get; set; }
    public bool IsActive { get; set; }
    public int Quantity { get; set; }
    public long TotalTicks { get; set; }
    public double Score { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public Guid CorrelationId { get; set; }
    public byte[]? RawBytes { get; set; }
    public BinaryData? Payload { get; set; }
    public int? OptionalQuantity { get; set; }
    public DateTimeOffset? OptionalDate { get; set; }
}

[TableSet]
public partial class EfEntityWithIdProperty
{
    public string? Id { get; set; }
    public string? Title { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(OrderId))]
public partial class EfAliasedKeyEntity
{
    public string? Description { get; set; }
}

[TableSet(TrackChanges = true)]
public partial class EfTrackedEntity
{
    public partial string? Title { get; set; }
    public partial int Views { get; set; }
}

[TableSet]
public partial class EfConvertedEntity
{
    public EfOrderStatus Status { get; set; }
    public EfOrderStatus? OptionalStatus { get; set; }
    public decimal Price { get; set; }
    public decimal? Discount { get; set; }
}

[TableSet(DisableTables = true, SupportBlobs = true)]
public partial class EfDisabledTablesEntity
{
    public string? Data { get; set; }
}

public sealed class EfPlainPocoEntity
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableStorage("ClassAttrTable")]
public partial class EfClassTableStorageEntity
{
    public string? Name { get; set; }
}

[TableSet]
[Table("StandardDataAnnotationTable")]
public partial class EfClassDataAnnotationTableEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer]
public partial class EfClassBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer("class-blob-container")]
public partial class EfClassBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[AppendBlobContainer]
public partial class EfClassAppendBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[AppendBlobContainer("class-append-container")]
public partial class EfClassAppendBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfDualPurposeEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropAppendBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropAppendBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableStorage("ClassTableForOverride")]
public partial class EfClassTableOverriddenByBlobPropEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer("class-blob-for-override")]
public partial class EfClassBlobOverriddenByTablePropEntity
{
    public string? Name { get; set; }
}

public class TableStorageModelTests
{
    private const string DevConnectionString = "UseDevelopmentStorage=true";

    private sealed class StandardTestDbContext(DbContextOptions<StandardTestDbContext> options) : DbContext(options)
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

    private sealed class CustomTableNameDbContext(DbContextOptions<CustomTableNameDbContext> options) : DbContext(options)
    {
        public DbSet<EfStandardEntity> StandardEntities => Set<EfStandardEntity>();
        public DbSet<EfTrackedEntity> TrackedEntities => Set<EfTrackedEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<EfStandardEntity>().ToTableStorage("CustomStandardTable");
            modelBuilder.Entity(typeof(EfTrackedEntity)).ToTableStorage("CustomTrackedTable");
        }
    }

    private sealed class NoDbSetDbContext(DbContextOptions<NoDbSetDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<EfStandardEntity>();
        }
    }

    private sealed class PlainPocoDbContext(DbContextOptions<PlainPocoDbContext> options) : DbContext(options)
    {
        public DbSet<EfPlainPocoEntity> PlainEntities => Set<EfPlainPocoEntity>();
    }

    private sealed class DisabledTablesDbContext(DbContextOptions<DisabledTablesDbContext> options) : DbContext(options)
    {
        public DbSet<EfDisabledTablesEntity> DisabledEntities => Set<EfDisabledTablesEntity>();
    }

    private sealed class WrongKeyDbContext(DbContextOptions<WrongKeyDbContext> options) : DbContext(options)
    {
        public DbSet<EfStandardEntity> StandardEntities => Set<EfStandardEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<EfStandardEntity>().HasKey(e => e.Name);
        }
    }

    private sealed class ConversionDbContext(DbContextOptions<ConversionDbContext> options) : DbContext(options)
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

    private static DbContextOptions<TContext> CreateOptions<TContext>()
        where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>()
            .UseTableStorage(DevConnectionString)
            .Options;

    [Fact]
    public void DbContext_ResolvesAllEfCoreServicesCleanly()
    {
        ServiceCollection services = new();
        services.AddDbContext<StandardTestDbContext>(options => options.UseTableStorage(DevConnectionString));

        using ServiceProvider serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using IServiceScope scope = serviceProvider.CreateScope();
        StandardTestDbContext context = scope.ServiceProvider.GetRequiredService<StandardTestDbContext>();

        IModel model = context.Model;
        Assert.NotNull(model);
        Assert.NotNull(context.GetService<IModelValidator>());
        Assert.NotNull(context.GetService<ITypeMappingSource>());
        Assert.NotNull(context.GetService<IStorageBackend>());
    }

    [Fact]
    public void StandardTableSetEntity_ConfiguresCompositeKeyConcurrencyAndDefaultTableName()
    {
        using StandardTestDbContext context = new(CreateOptions<StandardTestDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfStandardEntity))!;

        Assert.NotNull(entityType);
        Assert.Equal(TableStorageAnnotationNames.TableKind, entityType.GetStorageKind());
        Assert.Equal(nameof(StandardTestDbContext.StandardEntities), entityType.GetTableName());
        Assert.Equal(ModelInfo.DefaultPartitionKey, entityType.GetPartitionKeyPropertyName());
        Assert.Equal(ModelInfo.DefaultRowKey, entityType.GetRowKeyPropertyName());

        IKey primaryKey = entityType.FindPrimaryKey()!;
        Assert.NotNull(primaryKey);
        Assert.Equal([ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey], [.. primaryKey.Properties.Select(p => p.Name)]);

        IProperty etagProperty = entityType.FindProperty(nameof(ITableEntity.ETag))!;
        Assert.NotNull(etagProperty);
        Assert.True(etagProperty.IsConcurrencyToken);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, etagProperty.ValueGenerated);

        IProperty timestampProperty = entityType.FindProperty(nameof(ITableEntity.Timestamp))!;
        Assert.NotNull(timestampProperty);
        Assert.Equal(ValueGenerated.OnAddOrUpdate, timestampProperty.ValueGenerated);

        Assert.Null(entityType.FindProperty(nameof(IDictionary<string, object>.Keys)));
        Assert.Null(entityType.FindProperty(nameof(IDictionary<string, object>.Values)));
        Assert.Null(entityType.FindProperty(nameof(ICollection<KeyValuePair<string, object>>.Count)));
        Assert.Null(entityType.FindProperty(nameof(ICollection<KeyValuePair<string, object>>.IsReadOnly)));

        ModelInfo modelInfo = entityType.GetModelInfo();
        Assert.Equal(ModelInfo.DefaultPartitionKey, modelInfo.PartitionKey);
        Assert.Equal(ModelInfo.DefaultRowKey, modelInfo.RowKey);
        Assert.Equal(typeof(EfStandardEntity), modelInfo.EntityType);
        Assert.False(modelInfo.HasProxies());
    }

    [Fact]
    public void StandardTableSetEntity_WithIdProperty_StillUsesPartitionKeyAndRowKey()
    {
        using StandardTestDbContext context = new(CreateOptions<StandardTestDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfEntityWithIdProperty))!;

        IKey primaryKey = entityType.FindPrimaryKey()!;
        Assert.Equal([ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey], [.. primaryKey.Properties.Select(p => p.Name)]);
        Assert.NotNull(entityType.FindProperty(nameof(EfEntityWithIdProperty.Id)));
    }

    [Fact]
    public void EntityWithoutDbSet_FallsBackToShortNameForTableName()
    {
        using NoDbSetDbContext context = new(CreateOptions<NoDbSetDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfStandardEntity))!;

        Assert.Equal(nameof(EfStandardEntity), entityType.GetTableName());
    }

    [Fact]
    public void AliasedTableSetEntity_UsesProxyKeysAndIgnoresRawPartitionAndRowKey()
    {
        using StandardTestDbContext context = new(CreateOptions<StandardTestDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfAliasedKeyEntity))!;

        Assert.NotNull(entityType);
        Assert.Equal(nameof(EfAliasedKeyEntity.TenantId), entityType.GetPartitionKeyPropertyName());
        Assert.Equal(nameof(EfAliasedKeyEntity.OrderId), entityType.GetRowKeyPropertyName());

        IKey primaryKey = entityType.FindPrimaryKey()!;
        Assert.NotNull(primaryKey);
        Assert.Equal(
            [nameof(EfAliasedKeyEntity.TenantId), nameof(EfAliasedKeyEntity.OrderId)],
            [.. primaryKey.Properties.Select(p => p.Name)]);

        Assert.Null(entityType.FindProperty(ModelInfo.DefaultPartitionKey));
        Assert.Null(entityType.FindProperty(ModelInfo.DefaultRowKey));

        ModelInfo modelInfo = entityType.GetModelInfo();
        Assert.True(modelInfo.HasProxies());
        Assert.Equal(nameof(EfAliasedKeyEntity.TenantId), modelInfo.PartitionKey);
        Assert.Equal(nameof(EfAliasedKeyEntity.OrderId), modelInfo.RowKey);
    }

    [Fact]
    public void TrackChangesEntity_BuildsCleanlyWithNoExtraneousPropertiesMapped()
    {
        using StandardTestDbContext context = new(CreateOptions<StandardTestDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfTrackedEntity))!;

        Assert.NotNull(entityType);

        string[] propertyNames = [.. entityType.GetProperties().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal)];
        string[] expectedPropertyNames =
        [
            nameof(ITableEntity.ETag),
            ModelInfo.DefaultPartitionKey,
            ModelInfo.DefaultRowKey,
            nameof(ITableEntity.Timestamp),
            nameof(EfTrackedEntity.Title),
            nameof(EfTrackedEntity.Views)
        ];

        Assert.Equal(expectedPropertyNames, propertyNames);
    }

    [Fact]
    public void ToTableStorage_SetsTableNameAndStorageKindAnnotation()
    {
        using CustomTableNameDbContext context = new(CreateOptions<CustomTableNameDbContext>());

        IEntityType standardEntity = context.Model.FindEntityType(typeof(EfStandardEntity))!;
        Assert.Equal("CustomStandardTable", standardEntity.GetTableName());
        Assert.Equal(TableStorageAnnotationNames.TableKind, standardEntity.GetStorageKind());

        IEntityType trackedEntity = context.Model.FindEntityType(typeof(EfTrackedEntity))!;
        Assert.Equal("CustomTrackedTable", trackedEntity.GetTableName());
        Assert.Equal(TableStorageAnnotationNames.TableKind, trackedEntity.GetStorageKind());
    }

    [Fact]
    public void PlainPocoWithoutTableSet_FailsModelValidation()
    {
        using PlainPocoDbContext context = new(CreateOptions<PlainPocoDbContext>());

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => _ = context.Model);
        Assert.Contains("[TableSet]", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void DisabledTablesEntity_FailsModelValidation()
    {
        using DisabledTablesDbContext context = new(CreateOptions<DisabledTablesDbContext>());

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => _ = context.Model);
        Assert.Contains("DisableTables", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EntityWithWrongPrimaryKey_FailsModelValidation()
    {
        using WrongKeyDbContext context = new(CreateOptions<WrongKeyDbContext>());

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() => _ = context.Model);
        Assert.Contains("composite primary key", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void EnumAndDecimalPropertiesWithHasConversion_MapCleanly()
    {
        using ConversionDbContext context = new(CreateOptions<ConversionDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfConvertedEntity))!;

        IProperty statusProperty = entityType.FindProperty(nameof(EfConvertedEntity.Status))!;
        CoreTypeMapping statusMapping = statusProperty.GetTypeMapping();
        Assert.IsType<TableStorageTypeMapping>(statusMapping);
        Assert.Equal(typeof(EfOrderStatus), statusMapping.ClrType);
        Assert.Equal(typeof(string), statusMapping.Converter?.ProviderClrType);

        IProperty optionalStatusProperty = entityType.FindProperty(nameof(EfConvertedEntity.OptionalStatus))!;
        CoreTypeMapping optionalStatusMapping = optionalStatusProperty.GetTypeMapping();
        Assert.IsType<TableStorageTypeMapping>(optionalStatusMapping);
        Assert.Equal(typeof(int), optionalStatusMapping.Converter?.ProviderClrType);

        IProperty priceProperty = entityType.FindProperty(nameof(EfConvertedEntity.Price))!;
        CoreTypeMapping priceMapping = priceProperty.GetTypeMapping();
        Assert.IsType<TableStorageTypeMapping>(priceMapping);
        Assert.Equal(typeof(double), priceMapping.Converter?.ProviderClrType);

        IProperty discountProperty = entityType.FindProperty(nameof(EfConvertedEntity.Discount))!;
        CoreTypeMapping discountMapping = discountProperty.GetTypeMapping();
        Assert.IsType<TableStorageTypeMapping>(discountMapping);
        Assert.Equal(typeof(string), discountMapping.Converter?.ProviderClrType);
    }

    [Fact]
    public void UseTableStorage_ComposesMultipleConfigureTablesCallbacks()
    {
        bool firstCalled = false;
        bool secondCalled = false;

        DbContextOptions<StandardTestDbContext> options = new DbContextOptionsBuilder<StandardTestDbContext>()
            .UseTableStorage(
                DevConnectionString,
                tableOptions =>
                {
                    firstCalled = true;
                    tableOptions.PageSize = 42;
                },
                builder => builder.ConfigureTables(tableOptions =>
                {
                    secondCalled = true;
                    tableOptions.ChangesOnly = true;
                }))
            .Options;

        using StandardTestDbContext context = new(options);
        TableStorageClientProvider clientProvider = context.GetService<TableStorageClientProvider>();

        Assert.True(firstCalled);
        Assert.True(secondCalled);
        Assert.Equal(42, clientProvider.TableOptions.PageSize);
        Assert.True(clientProvider.TableOptions.ChangesOnly);
    }

    private sealed class DualPurposeDbContext(DbContextOptions<DualPurposeDbContext> options) : DbContext(options)
    {
        public DbSet<EfDualPurposeEntity> DualEntities => Set<EfDualPurposeEntity>();
    }

    private sealed class TableAttributeDbContext(DbContextOptions<TableAttributeDbContext> options) : DbContext(options)
    {
        public DbSet<EfClassTableStorageEntity> ClassAttrTables => Set<EfClassTableStorageEntity>();

        public DbSet<EfClassDataAnnotationTableEntity> DataAnnotationTables => Set<EfClassDataAnnotationTableEntity>();

        [TableStorage("PropOverrideTable")]
        public DbSet<EfClassTableOverriddenByBlobPropEntity> PropOverrideTables => Set<EfClassTableOverriddenByBlobPropEntity>();

        [TableStorage]
        public DbSet<EfStandardEntity> DefaultNamedTables => Set<EfStandardEntity>();
    }

    private sealed class MixedAttributeDbContext(DbContextOptions<MixedAttributeDbContext> options) : DbContext(options)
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

    private sealed class FluentOverridesAttributesDbContext(DbContextOptions<FluentOverridesAttributesDbContext> options) : DbContext(options)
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

    [Fact]
    public void TableStorageAndTableAttributes_OnClassAndDbSet_ConfigureTableNameAndPrecedence()
    {
        using TableAttributeDbContext context = new(CreateOptions<TableAttributeDbContext>());

        IEntityType classAttr = context.Model.FindEntityType(typeof(EfClassTableStorageEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, classAttr.GetStorageKind());
        Assert.Equal("ClassAttrTable", classAttr.GetTableName());

        IEntityType dataAnnotation = context.Model.FindEntityType(typeof(EfClassDataAnnotationTableEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, dataAnnotation.GetStorageKind());
        Assert.Equal("StandardDataAnnotationTable", dataAnnotation.GetTableName());

        IEntityType propOverride = context.Model.FindEntityType(typeof(EfClassTableOverriddenByBlobPropEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, propOverride.GetStorageKind());
        Assert.Equal("PropOverrideTable", propOverride.GetTableName());

        IEntityType defaultNamed = context.Model.FindEntityType(typeof(EfStandardEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, defaultNamed.GetStorageKind());
        Assert.Equal(nameof(TableAttributeDbContext.DefaultNamedTables), defaultNamed.GetTableName());
    }

    [Fact]
    public void BlobOnlyContext_WithoutOnModelCreating_DefaultsSupportBlobsEntitiesToBlobKind()
    {
        DbContextOptions<DualPurposeDbContext> options = new DbContextOptionsBuilder<DualPurposeDbContext>()
            .UseBlobStorage(DevConnectionString)
            .Options;

        using DualPurposeDbContext context = new(options);
        IEntityType entityType = context.Model.FindEntityType(typeof(EfDualPurposeEntity))!;

        Assert.Equal(TableStorageAnnotationNames.BlobKind, entityType.GetStorageKind());
        Assert.Equal("dualentities", entityType.GetBlobContainerName());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void MixedContext_WithAttributesAndNoOnModelCreating_BehavesIdenticallyRegardlessOfRegistrationOrder(bool tableFirst)
    {
        DbContextOptionsBuilder<MixedAttributeDbContext> builder = new();
        if (tableFirst)
        {
            builder.UseTableStorage(DevConnectionString).UseBlobStorage(DevConnectionString);
        }
        else
        {
            builder.UseBlobStorage(DevConnectionString).UseTableStorage(DevConnectionString);
        }

        using MixedAttributeDbContext context = new(builder.Options);

        IEntityType defaultTable = context.Model.FindEntityType(typeof(EfDualPurposeEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, defaultTable.GetStorageKind());
        Assert.Equal(nameof(MixedAttributeDbContext.DefaultTableEntities), defaultTable.GetTableName());

        IEntityType propTable = context.Model.FindEntityType(typeof(EfStandardEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, propTable.GetStorageKind());
        Assert.Equal("PropCustomTable", propTable.GetTableName());

        IEntityType dataAnnotationTable = context.Model.FindEntityType(typeof(EfClassDataAnnotationTableEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, dataAnnotationTable.GetStorageKind());
        Assert.Equal("StandardDataAnnotationTable", dataAnnotationTable.GetTableName());

        IEntityType classBlobDefault = context.Model.FindEntityType(typeof(EfClassBlobDefaultEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, classBlobDefault.GetStorageKind());
        Assert.Equal("classblobdefaults", classBlobDefault.GetBlobContainerName());

        IEntityType classBlobNamed = context.Model.FindEntityType(typeof(EfClassBlobNamedEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, classBlobNamed.GetStorageKind());
        Assert.Equal("class-blob-container", classBlobNamed.GetBlobContainerName());

        IEntityType classAppendDefault = context.Model.FindEntityType(typeof(EfClassAppendBlobDefaultEntity))!;
        Assert.Equal(TableStorageAnnotationNames.AppendBlobKind, classAppendDefault.GetStorageKind());
        Assert.Equal("classappenddefaults", classAppendDefault.GetBlobContainerName());

        IEntityType classAppendNamed = context.Model.FindEntityType(typeof(EfClassAppendBlobNamedEntity))!;
        Assert.Equal(TableStorageAnnotationNames.AppendBlobKind, classAppendNamed.GetStorageKind());
        Assert.Equal("class-append-container", classAppendNamed.GetBlobContainerName());

        IEntityType propBlobDefault = context.Model.FindEntityType(typeof(EfPropBlobDefaultEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, propBlobDefault.GetStorageKind());
        Assert.Equal("propblobdefaults", propBlobDefault.GetBlobContainerName());

        IEntityType propBlobNamed = context.Model.FindEntityType(typeof(EfPropBlobNamedEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, propBlobNamed.GetStorageKind());
        Assert.Equal("prop-custom-blob", propBlobNamed.GetBlobContainerName());

        IEntityType propAppendDefault = context.Model.FindEntityType(typeof(EfPropAppendBlobDefaultEntity))!;
        Assert.Equal(TableStorageAnnotationNames.AppendBlobKind, propAppendDefault.GetStorageKind());
        Assert.Equal("propappenddefaults", propAppendDefault.GetBlobContainerName());

        IEntityType propAppendNamed = context.Model.FindEntityType(typeof(EfPropAppendBlobNamedEntity))!;
        Assert.Equal(TableStorageAnnotationNames.AppendBlobKind, propAppendNamed.GetStorageKind());
        Assert.Equal("prop-custom-append", propAppendNamed.GetBlobContainerName());

        IEntityType blobPropOverClassTable = context.Model.FindEntityType(typeof(EfClassTableOverriddenByBlobPropEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, blobPropOverClassTable.GetStorageKind());
        Assert.Equal("prop-beats-class-table", blobPropOverClassTable.GetBlobContainerName());

        IEntityType tablePropOverClassBlob = context.Model.FindEntityType(typeof(EfClassBlobOverriddenByTablePropEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, tablePropOverClassBlob.GetStorageKind());
        Assert.Equal("PropBeatsClassBlob", tablePropOverClassBlob.GetTableName());
    }

    [Fact]
    public void FluentApi_OverridesAttributeConfiguration_ForTablesBlobsAndAppendBlobs()
    {
        DbContextOptions<FluentOverridesAttributesDbContext> options = new DbContextOptionsBuilder<FluentOverridesAttributesDbContext>()
            .UseTableStorage(DevConnectionString)
            .UseBlobStorage(DevConnectionString)
            .Options;

        using FluentOverridesAttributesDbContext context = new(options);

        IEntityType blobToTable = context.Model.FindEntityType(typeof(EfClassBlobNamedEntity))!;
        Assert.Equal(TableStorageAnnotationNames.TableKind, blobToTable.GetStorageKind());
        Assert.Equal("FluentTable", blobToTable.GetTableName());

        IEntityType tableToBlob = context.Model.FindEntityType(typeof(EfClassTableStorageEntity))!;
        Assert.Equal(TableStorageAnnotationNames.BlobKind, tableToBlob.GetStorageKind());
        Assert.Equal("fluent-blob", tableToBlob.GetBlobContainerName());

        IEntityType blobToAppend = context.Model.FindEntityType(typeof(EfPropBlobDefaultEntity))!;
        Assert.Equal(TableStorageAnnotationNames.AppendBlobKind, blobToAppend.GetStorageKind());
        Assert.Equal("fluent-append", blobToAppend.GetBlobContainerName());
    }

    [Fact]
    public void SameDbContextType_BlobOnlyAndMixedOptions_DoNotCollideInModelCache()
    {
        DbContextOptions<DualPurposeDbContext> blobOnlyOptions = new DbContextOptionsBuilder<DualPurposeDbContext>()
            .UseBlobStorage(DevConnectionString)
            .Options;

        DbContextOptions<DualPurposeDbContext> mixedTableFirstOptions = new DbContextOptionsBuilder<DualPurposeDbContext>()
            .UseTableStorage(DevConnectionString)
            .UseBlobStorage(DevConnectionString)
            .Options;

        DbContextOptions<DualPurposeDbContext> mixedBlobFirstOptions = new DbContextOptionsBuilder<DualPurposeDbContext>()
            .UseBlobStorage(DevConnectionString)
            .UseTableStorage(DevConnectionString)
            .Options;

        using DualPurposeDbContext blobOnlyContext = new(blobOnlyOptions);
        using DualPurposeDbContext mixedTableFirstContext = new(mixedTableFirstOptions);
        using DualPurposeDbContext mixedBlobFirstContext = new(mixedBlobFirstOptions);

        Assert.Equal(TableStorageAnnotationNames.BlobKind, blobOnlyContext.Model.FindEntityType(typeof(EfDualPurposeEntity))!.GetStorageKind());
        Assert.Equal(TableStorageAnnotationNames.TableKind, mixedTableFirstContext.Model.FindEntityType(typeof(EfDualPurposeEntity))!.GetStorageKind());
        Assert.Equal(TableStorageAnnotationNames.TableKind, mixedBlobFirstContext.Model.FindEntityType(typeof(EfDualPurposeEntity))!.GetStorageKind());
    }

    [Fact]
    public void DiScopeValidation_PassesForTableOnlyBlobOnlyAndMixedContexts()
    {
        ServiceCollection services = new();
        services.AddDbContext<StandardTestDbContext>(options => options.UseTableStorage(DevConnectionString));
        services.AddDbContext<DualPurposeDbContext>(options => options.UseBlobStorage(DevConnectionString));
        services.AddDbContext<MixedAttributeDbContext>(options => options.UseBlobStorage(DevConnectionString).UseTableStorage(DevConnectionString));

        using ServiceProvider serviceProvider = services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });

        using IServiceScope scope = serviceProvider.CreateScope();

        StandardTestDbContext tableOnly = scope.ServiceProvider.GetRequiredService<StandardTestDbContext>();
        Assert.Equal(TableStorageAnnotationNames.TableKind, tableOnly.Model.FindEntityType(typeof(EfStandardEntity))!.GetStorageKind());

        DualPurposeDbContext blobOnly = scope.ServiceProvider.GetRequiredService<DualPurposeDbContext>();
        Assert.Equal(TableStorageAnnotationNames.BlobKind, blobOnly.Model.FindEntityType(typeof(EfDualPurposeEntity))!.GetStorageKind());

        MixedAttributeDbContext mixed = scope.ServiceProvider.GetRequiredService<MixedAttributeDbContext>();
        Assert.Equal(TableStorageAnnotationNames.TableKind, mixed.Model.FindEntityType(typeof(EfDualPurposeEntity))!.GetStorageKind());
        Assert.Equal(TableStorageAnnotationNames.BlobKind, mixed.Model.FindEntityType(typeof(EfPropBlobNamedEntity))!.GetStorageKind());
    }

    [Fact]
    public void TableStorageBackend_CanHandle_MatchesDefaultAndTableKindOnly()
    {
        using StandardTestDbContext context = new(CreateOptions<StandardTestDbContext>());
        IEntityType entityType = context.Model.FindEntityType(typeof(EfStandardEntity))!;

        TableStorageBackend backend = new(context.GetService<TableStorageClientProvider>());
        Assert.True(backend.CanHandle(entityType));

        ModelBuilder modelBuilder = new();
        IMutableEntityType blobEntity = modelBuilder.Entity<EfStandardEntity>().Metadata;
        blobEntity.SetStorageKind(TableStorageAnnotationNames.BlobKind);
        Assert.False(backend.CanHandle(blobEntity));

        blobEntity.SetStorageKind(null);
        Assert.True(backend.CanHandle(blobEntity));
    }
}
