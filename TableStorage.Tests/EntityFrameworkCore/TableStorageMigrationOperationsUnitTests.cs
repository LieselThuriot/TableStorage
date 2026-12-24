using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Migrations.Operations;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class TableStorageMigrationOperationsUnitTests
{
    private static MigrationTestContext CreateContext()
    {
        DbContextOptions<MigrationTestContext> options = new DbContextOptionsBuilder<MigrationTestContext>()
            .UseTableStorage(AzuriteFixture.DevelopmentStorageConnectionString)
            .UseBlobStorage(AzuriteFixture.DevelopmentStorageConnectionString)
            .Options;

        return new MigrationTestContext(options);
    }

    [Fact]
    public void Builder_ResourceLifecycleMethods_RecordExpectedOperations()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new(context.Model);

        _ = builder
            .CreateTable("RawTable")
            .CreateTable<EfStandardEntity>()
            .DeleteTable("OldRawTable")
            .DeleteTable<EfAliasedKeyEntity>()
            .CopyTable("SourceTable", "TargetTable", overwrite: true)
            .RenameTable("LegacyTable", "ModernTable");

        Assert.Equal(6, builder.Operations.Count);

        CreateTableOperation createRaw = Assert.IsType<CreateTableOperation>(builder.Operations[0]);
        Assert.Equal("RawTable", createRaw.TableName);

        CreateTableOperation createTyped = Assert.IsType<CreateTableOperation>(builder.Operations[1]);
        Assert.Equal("OrdersTable", createTyped.TableName);

        DeleteTableOperation deleteRaw = Assert.IsType<DeleteTableOperation>(builder.Operations[2]);
        Assert.Equal("OldRawTable", deleteRaw.TableName);

        DeleteTableOperation deleteTyped = Assert.IsType<DeleteTableOperation>(builder.Operations[3]);
        Assert.Equal("AliasedTable", deleteTyped.TableName);

        CopyTableOperation copy = Assert.IsType<CopyTableOperation>(builder.Operations[4]);
        Assert.Equal("SourceTable", copy.SourceTableName);
        Assert.Equal("TargetTable", copy.TargetTableName);
        Assert.True(copy.Overwrite);

        RenameTableOperation rename = Assert.IsType<RenameTableOperation>(builder.Operations[5]);
        Assert.Equal("LegacyTable", rename.OldTableName);
        Assert.Equal("ModernTable", rename.NewTableName);
    }

    [Fact]
    public void Builder_CreateTablesForModel_CreatesDistinctTableEntitiesInDeterministicOrderAndIgnoresBlobEntities()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new StorageMigrationBuilder(context.Model).CreateTablesForModel();

        string[] tableNames = [.. builder.Operations.Select(op => Assert.IsType<CreateTableOperation>(op).TableName)];
        Assert.Equal(["AliasedTable", "ConvertedTable", "OrdersTable", "VehiclesTable"], tableNames);
    }

    [Fact]
    public void Builder_UntypedDataMethods_RecordExpectedOperations()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new(context.Model);
        Func<TableEntity, TableEntity?> transform = static entity => entity;
        TableEntity seed = new("pk", "rk") { ["Name"] = "Item" };

        _ = builder
            .AddEntityProperty("T1", "Status", "Active", overwriteExisting: true, filter: "PartitionKey eq 'p1'")
            .RenameEntityProperty("T1", "OldName", "NewName", filter: "PartitionKey eq 'p2'")
            .RemoveEntityProperty("T1", "Legacy", filter: "PartitionKey eq 'p3'")
            .TransformEntities("T1", transform, filter: "PartitionKey eq 'p4'")
            .SeedEntities("T1", [seed], upsert: false);

        Assert.Equal(5, builder.Operations.Count);

        AddEntityPropertyOperation add = Assert.IsType<AddEntityPropertyOperation>(builder.Operations[0]);
        Assert.Equal("T1", add.TableName);
        Assert.Equal("Status", add.PropertyName);
        Assert.Equal("Active", add.DefaultValue);
        Assert.True(add.OverwriteExisting);
        Assert.Equal("PartitionKey eq 'p1'", add.Filter);

        RenameEntityPropertyOperation rename = Assert.IsType<RenameEntityPropertyOperation>(builder.Operations[1]);
        Assert.Equal("T1", rename.TableName);
        Assert.Equal("OldName", rename.OldPropertyName);
        Assert.Equal("NewName", rename.NewPropertyName);
        Assert.Equal("PartitionKey eq 'p2'", rename.Filter);

        RemoveEntityPropertyOperation remove = Assert.IsType<RemoveEntityPropertyOperation>(builder.Operations[2]);
        Assert.Equal("T1", remove.TableName);
        Assert.Equal("Legacy", remove.PropertyName);
        Assert.Equal("PartitionKey eq 'p3'", remove.Filter);

        TransformEntitiesOperation transformOp = Assert.IsType<TransformEntitiesOperation>(builder.Operations[3]);
        Assert.Equal("T1", transformOp.TableName);
        Assert.Same(transform, transformOp.Transform);
        Assert.Equal("PartitionKey eq 'p4'", transformOp.Filter);

        SeedEntitiesOperation seedOp = Assert.IsType<SeedEntitiesOperation>(builder.Operations[4]);
        Assert.Equal("T1", seedOp.TableName);
        Assert.False(seedOp.Upsert);
        Assert.Single(seedOp.Entities);
        Assert.Same(seed, seedOp.Entities[0]);
    }

    [Fact]
    public void Builder_TypedPropertyMethods_ResolveTableNamesAndApplyValueConverters()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new(context.Model);
        Func<TableEntity, TableEntity?> transform = static entity => entity;

        _ = builder
            .AddProperty<EfConvertedEntity, EfOrderStatus>(e => e.Status, EfOrderStatus.Shipped, overwriteExisting: true, filter: "PartitionKey eq 'p1'")
            .AddProperty<EfConvertedEntity, decimal>(e => e.Price, 19.95m)
            .RenameProperty<EfStandardEntity>("OldQty", e => e.Quantity, filter: "PartitionKey eq 'p2'")
            .RenameProperty<EfStandardEntity>("LegacyTitle", "Name")
            .RemoveProperty<EfStandardEntity>("Obsolete", filter: "PartitionKey eq 'p3'")
            .RemoveProperty<EfStandardEntity>(e => e.Score)
            .TransformEntities<EfStandardEntity>(transform, filter: "PartitionKey eq 'p4'");

        Assert.Equal(7, builder.Operations.Count);

        AddEntityPropertyOperation addEnum = Assert.IsType<AddEntityPropertyOperation>(builder.Operations[0]);
        Assert.Equal("ConvertedTable", addEnum.TableName);
        Assert.Equal(nameof(EfConvertedEntity.Status), addEnum.PropertyName);
        Assert.Equal("Shipped", addEnum.DefaultValue);
        Assert.True(addEnum.OverwriteExisting);
        Assert.Equal("PartitionKey eq 'p1'", addEnum.Filter);

        AddEntityPropertyOperation addDecimal = Assert.IsType<AddEntityPropertyOperation>(builder.Operations[1]);
        Assert.Equal("ConvertedTable", addDecimal.TableName);
        Assert.Equal(nameof(EfConvertedEntity.Price), addDecimal.PropertyName);
        Assert.Equal(19.95d, Assert.IsType<double>(addDecimal.DefaultValue), precision: 6);

        RenameEntityPropertyOperation renameExpr = Assert.IsType<RenameEntityPropertyOperation>(builder.Operations[2]);
        Assert.Equal("OrdersTable", renameExpr.TableName);
        Assert.Equal("OldQty", renameExpr.OldPropertyName);
        Assert.Equal(nameof(EfStandardEntity.Quantity), renameExpr.NewPropertyName);
        Assert.Equal("PartitionKey eq 'p2'", renameExpr.Filter);

        RenameEntityPropertyOperation renameStr = Assert.IsType<RenameEntityPropertyOperation>(builder.Operations[3]);
        Assert.Equal("OrdersTable", renameStr.TableName);
        Assert.Equal("LegacyTitle", renameStr.OldPropertyName);
        Assert.Equal("Name", renameStr.NewPropertyName);

        RemoveEntityPropertyOperation removeStr = Assert.IsType<RemoveEntityPropertyOperation>(builder.Operations[4]);
        Assert.Equal("OrdersTable", removeStr.TableName);
        Assert.Equal("Obsolete", removeStr.PropertyName);
        Assert.Equal("PartitionKey eq 'p3'", removeStr.Filter);

        RemoveEntityPropertyOperation removeExpr = Assert.IsType<RemoveEntityPropertyOperation>(builder.Operations[5]);
        Assert.Equal("OrdersTable", removeExpr.TableName);
        Assert.Equal(nameof(EfStandardEntity.Score), removeExpr.PropertyName);

        TransformEntitiesOperation transformOp = Assert.IsType<TransformEntitiesOperation>(builder.Operations[6]);
        Assert.Equal("OrdersTable", transformOp.TableName);
        Assert.Same(transform, transformOp.Transform);
        Assert.Equal("PartitionKey eq 'p4'", transformOp.Filter);
    }

    [Fact]
    public void Builder_SeedTyped_ConvertsKeyAliasesValueConvertersAndTphDiscriminator()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new(context.Model);

        EfAliasedKeyEntity aliased = new()
        {
            TenantId = "tenant-1",
            OrderId = "order-42",
            Description = "Express"
        };

        EfConvertedEntity converted = new()
        {
            PartitionKey = "conv-pk",
            RowKey = "conv-rk",
            Status = EfOrderStatus.Delivered,
            Price = 12.50m
        };

        TphCustomer customer = new()
        {
            PartitionKey = "fleet-1",
            RowKey = "cust-1",
            CreatedBy = "admin",
            Name = "Ada",
            Credit = 42
        };

        _ = builder
            .Seed([aliased], upsert: false)
            .Seed([converted], upsert: true)
            .Seed<TphBaseRecord>([customer]);

        Assert.Equal(3, builder.Operations.Count);

        SeedEntitiesOperation aliasedOp = Assert.IsType<SeedEntitiesOperation>(builder.Operations[0]);
        Assert.Equal("AliasedTable", aliasedOp.TableName);
        Assert.False(aliasedOp.Upsert);
        TableEntity aliasedEntity = Assert.Single(aliasedOp.Entities);
        Assert.Equal("tenant-1", aliasedEntity.PartitionKey);
        Assert.Equal("order-42", aliasedEntity.RowKey);
        Assert.Equal("Express", aliasedEntity["Description"]);
        Assert.False(aliasedEntity.ContainsKey(nameof(EfAliasedKeyEntity.TenantId)));
        Assert.False(aliasedEntity.ContainsKey(nameof(EfAliasedKeyEntity.OrderId)));

        SeedEntitiesOperation convertedOp = Assert.IsType<SeedEntitiesOperation>(builder.Operations[1]);
        Assert.Equal("ConvertedTable", convertedOp.TableName);
        Assert.True(convertedOp.Upsert);
        TableEntity convertedEntity = Assert.Single(convertedOp.Entities);
        Assert.Equal("conv-pk", convertedEntity.PartitionKey);
        Assert.Equal("conv-rk", convertedEntity.RowKey);
        Assert.Equal("Delivered", convertedEntity[nameof(EfConvertedEntity.Status)]);
        Assert.Equal(12.50d, Assert.IsType<double>(convertedEntity[nameof(EfConvertedEntity.Price)]), precision: 6);

        SeedEntitiesOperation tphOp = Assert.IsType<SeedEntitiesOperation>(builder.Operations[2]);
        Assert.Equal("VehiclesTable", tphOp.TableName);
        TableEntity tphEntity = Assert.Single(tphOp.Entities);
        Assert.Equal("fleet-1", tphEntity.PartitionKey);
        Assert.Equal("cust-1", tphEntity.RowKey);
        Assert.Equal("admin", tphEntity[nameof(TphBaseRecord.CreatedBy)]);
        Assert.Equal("Ada", tphEntity[nameof(TphCustomer.Name)]);
        Assert.Equal(42, tphEntity[nameof(TphCustomer.Credit)]);
        Assert.Equal("Customer", tphEntity[TableStorageAnnotationNames.DefaultDiscriminatorPropertyName]);
    }

    [Fact]
    public void Executor_CanExecute_MatchesAllTableOperationsAndRejectsOthers()
    {
        using MigrationTestContext context = CreateContext();
        TableStorageMigrationOperationExecutor executor = new(context.GetService<TableStorageClientProvider>());

        StorageMigrationOperation[] supported =
        [
            new CreateTableOperation("T"),
            new DeleteTableOperation("T"),
            new CopyTableOperation("A", "B"),
            new RenameTableOperation("A", "B"),
            new AddEntityPropertyOperation("T", "P", 1),
            new RenameEntityPropertyOperation("T", "Old", "New"),
            new RemoveEntityPropertyOperation("T", "P"),
            new TransformEntitiesOperation("T", static e => e),
            new SeedEntitiesOperation("T", [])
        ];

        Assert.All(supported, operation => Assert.True(executor.CanExecute(operation)));
        Assert.False(executor.CanExecute(new CustomMigrationOperation(static (_, _) => Task.CompletedTask)));
        Assert.False(executor.CanExecute(new UnknownOperation()));
    }

    [Fact]
    public void ServiceRegistration_RegistersTableStorageMigrationOperationExecutor()
    {
        using MigrationTestContext context = CreateContext();
        IEnumerable<IStorageMigrationOperationExecutor> executors = context.GetService<IEnumerable<IStorageMigrationOperationExecutor>>();

        Assert.Contains(executors, static executor => executor is TableStorageMigrationOperationExecutor);
    }

    [Fact]
    public void Validation_InvalidArgumentsAndUnmappedEntities_Throw()
    {
        using MigrationTestContext context = CreateContext();
        StorageMigrationBuilder builder = new(context.Model);

        Assert.ThrowsAny<ArgumentException>(() => new CreateTableOperation(""));
        Assert.ThrowsAny<ArgumentException>(() => new CreateTableOperation("   "));
        Assert.ThrowsAny<ArgumentException>(() => new DeleteTableOperation(""));
        Assert.Throws<ArgumentException>(() => new CopyTableOperation("Same", "same"));
        Assert.Throws<ArgumentException>(() => new RenameTableOperation("Same", "SAME"));
        Assert.ThrowsAny<ArgumentException>(() => new AddEntityPropertyOperation("T", " ", 1));
        Assert.Throws<ArgumentException>(() => new RenameEntityPropertyOperation("T", "Prop", "Prop"));
        Assert.ThrowsAny<ArgumentException>(() => new RemoveEntityPropertyOperation(" ", "Prop"));
        Assert.Throws<ArgumentNullException>(() => new TransformEntitiesOperation("T", null!));
        Assert.Throws<ArgumentNullException>(() => new SeedEntitiesOperation("T", null!));
        Assert.Throws<ArgumentException>(() => new SeedEntitiesOperation("T", [null!]));

        InvalidOperationException missingEntityEx = Assert.Throws<InvalidOperationException>(() => builder.CreateTable<EfPlainPocoEntity>());
        Assert.Contains(nameof(EfPlainPocoEntity), missingEntityEx.Message, StringComparison.Ordinal);

        InvalidOperationException blobEntityEx = Assert.Throws<InvalidOperationException>(() => builder.CreateTable<EfDisabledTablesEntity>());
        Assert.Contains(TableStorageAnnotationNames.BlobKind, blobEntityEx.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => builder.DeleteTable<EfDisabledTablesEntity>());
        Assert.Throws<ArgumentException>(() => builder.AddProperty<EfStandardEntity, int>(static e => e.Quantity + 1, 5));
        Assert.Throws<ArgumentException>(() => builder.Seed([new EfStandardEntity { PartitionKey = "p", RowKey = "r" }, null!]));
    }

    private sealed class UnknownOperation : StorageMigrationOperation;

    private sealed class MigrationTestContext(DbContextOptions<MigrationTestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            _ = modelBuilder.Entity<EfStandardEntity>().ToTableStorage("OrdersTable");
            _ = modelBuilder.Entity<EfAliasedKeyEntity>().ToTableStorage("AliasedTable");
            _ = modelBuilder.Entity<EfConvertedEntity>(entity =>
            {
                _ = entity.ToTableStorage("ConvertedTable");
                _ = entity.Property(e => e.Status).HasConversion<string>();
                _ = entity.Property(e => e.Price).HasConversion<double>();
            });

            _ = modelBuilder.Entity<TphBaseRecord>(entity =>
            {
                _ = entity.ToTableStorage("VehiclesTable");
                _ = entity.HasDiscriminator<string>(TableStorageAnnotationNames.DefaultDiscriminatorPropertyName)
                    .HasValue<TphCustomer>("Customer");
            });
            _ = modelBuilder.Entity<TphCustomer>();

            _ = modelBuilder.Entity<EfDisabledTablesEntity>().ToBlobContainer("blobs");
        }
    }
}