using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.EntityFrameworkCore;
using TableStorage.Fluent;
using TableStorage.Tests.Infrastructure;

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

/// <summary>
/// TableStorage.Fluent context used to write and read the same TPH table through the wire-compatible fluent entity.
/// </summary>
[TableContext]
public partial class TphFluentTableContext
{
    public TableSet<FluentTableEntity<TphCustomer, TphOrder>> Records { get; set; }
}

[Collection("Azurite Collection")]
public sealed class TableStorageTphIntegrationTests(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private readonly string _tableSuffix = Guid.NewGuid().ToString("N")[..16];
    private ServiceProvider? _fluentServices;

    private string RecordsTableName => $"TphRecords{_tableSuffix}";

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await using (TphDbContext context = CreateContext())
        {
            await context.Database.EnsureDeletedAsync();
        }

        if (_fluentServices is not null)
        {
            await _fluentServices.DisposeAsync();
        }
    }

    private TphDbContext CreateContext(Action<TableOptions>? configureTables = null)
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(azuriteFixture.ConnectionString, configureTables)
            .ReplaceService<IModelCacheKeyFactory, TphModelCacheKeyFactory>()
            .Options;

        return new TphDbContext(options, _tableSuffix);
    }

    private async Task EnsureSchemaAsync()
    {
        await using TphDbContext context = CreateContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    private TableSet<FluentTableEntity<TphCustomer, TphOrder>> FluentRecords()
    {
        _fluentServices ??= BuildFluentServices();
        return _fluentServices.GetRequiredService<TphFluentTableContext>()
            .GetTableSet<FluentTableEntity<TphCustomer, TphOrder>>(RecordsTableName);
    }

    private ServiceProvider BuildFluentServices()
    {
        ServiceCollection services = new();
        services.AddTphFluentTableContext(
            azuriteFixture.ConnectionString,
            configure: x => x.CreateTableIfNotExists = CreateIfNotExistsMode.Once);

        return services.BuildServiceProvider();
    }

    private async Task SeedMixedRecordsAsync()
    {
        await EnsureSchemaAsync();

        await using TphDbContext writer = CreateContext();
        await writer.Records.AddRangeAsync(
            [
                new TphCustomer { PartitionKey = "tenant-a", RowKey = "cust-1", Name = "Alice", Credit = 100, CreatedBy = "seed" },
                new TphOrder { PartitionKey = "tenant-a", RowKey = "ord-1", Total = 42.5, Items = 3 },
                new TphCustomer { PartitionKey = "tenant-b", RowKey = "cust-2", Name = "Bob", Credit = 5 },
                new TphOrder { PartitionKey = "tenant-b", RowKey = "ord-2", Total = 7, Items = 1 }
            ],
            TestContext.Current.CancellationToken);
        await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private TableClient RawRecordsTable()
        => new(azuriteFixture.ConnectionString, RecordsTableName);

    private static object?[] Key(string partitionKey, string rowKey) => [partitionKey, rowKey];

    [Fact]
    public async Task AddCustomerAndOrder_InSingleSaveChanges_PersistsBothTypes()
    {
        await EnsureSchemaAsync();

        await using (TphDbContext writer = CreateContext())
        {
            await writer.Records.AddAsync(new TphCustomer { PartitionKey = "mixed", RowKey = "c1", Name = "Carol", Credit = 1 }, TestContext.Current.CancellationToken);
            await writer.Records.AddAsync(new TphOrder { PartitionKey = "mixed", RowKey = "o1", Total = 1.5, Items = 2 }, TestContext.Current.CancellationToken);
            Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using TphDbContext reader = CreateContext();
        Assert.Equal(1, await reader.Customers.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, await reader.Orders.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ToListAsync_ReturnsConcreteTypes_WithDerivedPropertiesIntact()
    {
        await SeedMixedRecordsAsync();
        await using TphDbContext reader = CreateContext();

        List<TphBaseRecord> records = await reader.Records.ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(4, records.Count);

        TphCustomer alice = Assert.IsType<TphCustomer>(records.Single(r => r.RowKey == "cust-1"));
        Assert.Equal("Alice", alice.Name);
        Assert.Equal(100, alice.Credit);
        Assert.Equal("seed", alice.CreatedBy);

        TphOrder order = Assert.IsType<TphOrder>(records.Single(r => r.RowKey == "ord-1"));
        Assert.Equal(42.5, order.Total);
        Assert.Equal(3, order.Items);
    }

    [Fact]
    public async Task OfType_WithWhereSelectCountAnyFirstOrDefaultAndTake_ReturnsOnlyDerivedType()
    {
        await SeedMixedRecordsAsync();
        await using TphDbContext reader = CreateContext();

        List<TphCustomer> rich = await reader.Records.OfType<TphCustomer>()
            .Where(c => c.Credit >= 50)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal("cust-1", Assert.Single(rich).RowKey);

        List<string?> names = await reader.Records.OfType<TphCustomer>()
            .Select(c => c.Name)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(["Alice", "Bob"], names.OrderBy(n => n, StringComparer.Ordinal));

        Assert.Equal(2, await reader.Records.OfType<TphCustomer>().CountAsync(TestContext.Current.CancellationToken));
        Assert.True(await reader.Records.OfType<TphOrder>().AnyAsync(TestContext.Current.CancellationToken));
        Assert.False(await reader.Records.OfType<TphOrder>().AnyAsync(o => o.Items > 100, TestContext.Current.CancellationToken));

        TphOrder? bigOrder = await reader.Records.OfType<TphOrder>()
            .FirstOrDefaultAsync(o => o.Total > 40, TestContext.Current.CancellationToken);
        Assert.Equal("ord-1", bigOrder?.RowKey);

        List<TphOrder> taken = await reader.Records.OfType<TphOrder>()
            .Take(1)
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Single(taken);
    }

    [Fact]
    public async Task WhereIsDerivedType_FiltersByDiscriminator()
    {
        await SeedMixedRecordsAsync();
        await using TphDbContext reader = CreateContext();

        List<TphBaseRecord> customers = await reader.Records
            .Where(r => r is TphCustomer)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, customers.Count);
        Assert.All(customers, r => Assert.IsType<TphCustomer>(r));
    }

    [Fact]
    public async Task FindAsync_ReturnsExactConcreteType_AndDerivedSetReturnsNullForOtherType()
    {
        await SeedMixedRecordsAsync();
        await using TphDbContext reader = CreateContext();

        TphBaseRecord? order = await reader.Records.FindAsync(Key("tenant-a", "ord-1"), TestContext.Current.CancellationToken);
        Assert.IsType<TphOrder>(order);

        TphBaseRecord? customer = await reader.Records.FindAsync(Key("tenant-a", "cust-1"), TestContext.Current.CancellationToken);
        Assert.IsType<TphCustomer>(customer);

        Assert.Null(await reader.Customers.FindAsync(Key("tenant-a", "ord-1"), TestContext.Current.CancellationToken));
        Assert.Null(await reader.Orders.FindAsync(Key("tenant-a", "cust-1"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RemoveDerivedEntity_ThroughBaseSet_DeletesOnlyThatRow()
    {
        await SeedMixedRecordsAsync();

        await using (TphDbContext remover = CreateContext())
        {
            TphOrder order = await remover.Orders.FirstAsync(o => o.RowKey == "ord-2", TestContext.Current.CancellationToken);
            remover.Records.Remove(order);
            Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using TphDbContext reader = CreateContext();
        Assert.Null(await reader.Orders.FindAsync(Key("tenant-b", "ord-2"), TestContext.Current.CancellationToken));
        Assert.NotNull(await reader.Customers.FindAsync(Key("tenant-b", "cust-2"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueriedDerivedEntity_IsTrackedWithDiscriminatorAndNotModified()
    {
        await SeedMixedRecordsAsync();
        await using TphDbContext reader = CreateContext();

        TphCustomer customer = await reader.Customers.FirstAsync(c => c.RowKey == "cust-1", TestContext.Current.CancellationToken);

        Assert.Equal("TphCustomer", reader.Entry(customer).Property("$type").CurrentValue);
        Assert.False(reader.Entry(customer).Property("$type").IsModified);
        Assert.Equal(EntityState.Unchanged, reader.Entry(customer).State);
    }

    [Theory]
    [InlineData(TableUpdateMode.Merge)]
    [InlineData(TableUpdateMode.Replace)]
    public async Task ModifyDerivedProperty_SaveChangesAsync_KeepsDiscriminatorAndProperties(TableUpdateMode mode)
    {
        await SeedMixedRecordsAsync();
        string expectedName = $"Alice-{mode}";

        await using (TphDbContext updater = CreateContext(options => options.TableMode = mode))
        {
            TphCustomer customer = await updater.Customers.FirstAsync(c => c.RowKey == "cust-1", TestContext.Current.CancellationToken);
            customer.Name = expectedName;
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        Response<TableEntity> raw = await RawRecordsTable().GetEntityAsync<TableEntity>("tenant-a", "cust-1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("TphCustomer", raw.Value["$type"]);
        Assert.Equal(expectedName, raw.Value["Name"]);
        Assert.Equal(100, raw.Value["Credit"]);
        Assert.Equal("seed", raw.Value["CreatedBy"]);

        await using TphDbContext reader = CreateContext();
        TphCustomer reloaded = await reader.Customers.FindAsync(Key("tenant-a", "cust-1"), TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Customer missing.");
        Assert.Equal(expectedName, reloaded.Name);
        Assert.Equal(100, reloaded.Credit);
    }

    [Fact]
    public async Task TrackChangesDerivedEntity_IsChangedFalseAfterQueryAndAfterSave()
    {
        await EnsureSchemaAsync();

        await using (TphDbContext writer = CreateContext())
        {
            await writer.TrackedNotes.AddAsync(new TphTrackedNote { PartitionKey = "notes", RowKey = "n1", Text = "first" }, TestContext.Current.CancellationToken);
            Assert.Equal(1, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using TphDbContext updater = CreateContext();
        TphTrackedNote note = await updater.TrackedNotes.FirstAsync(TestContext.Current.CancellationToken);
        Assert.False(note.IsChanged());

        note.Text = "second";
        Assert.True(note.IsChanged());
        Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        Assert.False(note.IsChanged());

        await using TphDbContext verifier = CreateContext();
        TphBaseRecord stored = await verifier.Records.FindAsync(Key("notes", "n1"), TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Note missing.");
        Assert.Equal("second", Assert.IsType<TphTrackedNote>(stored).Text);
    }

    [Fact]
    public async Task ConcurrentUpdateOfDerivedEntity_FromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await SeedMixedRecordsAsync();

        await using TphDbContext contextA = CreateContext();
        await using TphDbContext contextB = CreateContext();

        TphCustomer customerA = await contextA.Customers.FirstAsync(c => c.RowKey == "cust-1", TestContext.Current.CancellationToken);
        TphCustomer customerB = await contextB.Customers.FirstAsync(c => c.RowKey == "cust-1", TestContext.Current.CancellationToken);

        customerA.Name = "from-a";
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        customerB.Name = "from-b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ConcurrentUpdateOfOrder_ThroughBaseSet_FromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await SeedMixedRecordsAsync();

        await using TphDbContext contextA = CreateContext();
        await using TphDbContext contextB = CreateContext();

        TphBaseRecord orderA = await contextA.Records.FindAsync(Key("tenant-a", "ord-1"), TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Order missing.");
        TphBaseRecord orderB = await contextB.Records.FindAsync(Key("tenant-a", "ord-1"), TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Order missing.");

        Assert.IsType<TphOrder>(orderA).Items = 10;
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.IsType<TphOrder>(orderB).Items = 20;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PartitionKeyDiscriminator_RoundTripsCrudAndOfType()
    {
        await EnsureSchemaAsync();

        await using (TphDbContext writer = CreateContext())
        {
            await writer.KeyedRecords.AddRangeAsync(
                [
                    new TphKeyedCustomer { PartitionKey = nameof(TphKeyedCustomer), RowKey = "kc-1", Name = "Keyed", CreatedBy = "keyed" },
                    new TphKeyedOrder { PartitionKey = nameof(TphKeyedOrder), RowKey = "ko-1", Total = 9.5 }
                ],
                TestContext.Current.CancellationToken);
            Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (TphDbContext reader = CreateContext())
        {
            List<TphKeyedBaseRecord> all = await reader.KeyedRecords.ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, all.Count);

            TphKeyedCustomer customer = Assert.IsType<TphKeyedCustomer>(
                await reader.KeyedRecords.FindAsync(Key(nameof(TphKeyedCustomer), "kc-1"), TestContext.Current.CancellationToken));
            Assert.Equal("Keyed", customer.Name);
            Assert.Equal("keyed", customer.CreatedBy);

            Assert.Equal(1, await reader.KeyedRecords.OfType<TphKeyedCustomer>().CountAsync(TestContext.Current.CancellationToken));
            Assert.Equal(1, await reader.KeyedRecords.OfType<TphKeyedOrder>().CountAsync(TestContext.Current.CancellationToken));
        }

        await using (TphDbContext updater = CreateContext())
        {
            TphKeyedOrder order = await updater.KeyedRecords.OfType<TphKeyedOrder>().SingleAsync(TestContext.Current.CancellationToken);
            order.Total = 10.25;
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (TphDbContext remover = CreateContext())
        {
            TphKeyedCustomer customer = await remover.KeyedRecords.OfType<TphKeyedCustomer>().SingleAsync(TestContext.Current.CancellationToken);
            remover.KeyedRecords.Remove(customer);
            Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using TphDbContext verifier = CreateContext();
        Assert.Null(await verifier.KeyedRecords.FindAsync(Key(nameof(TphKeyedCustomer), "kc-1"), TestContext.Current.CancellationToken));
        TphKeyedBaseRecord remaining = await verifier.KeyedRecords.FindAsync(Key(nameof(TphKeyedOrder), "ko-1"), TestContext.Current.CancellationToken)
            ?? throw new InvalidOperationException("Order missing.");
        Assert.Equal(10.25, Assert.IsType<TphKeyedOrder>(remaining).Total);
    }

    [Fact]
    public async Task FluentWrite_IsReadBackAsConcreteTypeByEfCore()
    {
        await EnsureSchemaAsync();

        await FluentRecords().UpsertEntityAsync(
            new TphCustomer { PartitionKey = "wire", RowKey = "c1", Name = "Fluent Customer", Credit = 12, CreatedBy = "fluent" },
            TestContext.Current.CancellationToken);

        TphBaseRecord? stored;
        await using (TphDbContext reader = CreateContext())
        {
            stored = await reader.Records.FindAsync(Key("wire", "c1"), TestContext.Current.CancellationToken);
        }

        TphCustomer customer = Assert.IsType<TphCustomer>(stored);
        Assert.Equal("Fluent Customer", customer.Name);
        Assert.Equal(12, customer.Credit);
        Assert.Equal("fluent", customer.CreatedBy);

        Response<TableEntity> raw = await RawRecordsTable().GetEntityAsync<TableEntity>("wire", "c1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("TphCustomer", raw.Value["$type"]);
    }

    [Fact]
    public async Task FluentWrite_ThenEfCoreUpdate_IsReadBackBySwitchCase()
    {
        await EnsureSchemaAsync();

        await FluentRecords().UpsertEntityAsync(
            new TphOrder { PartitionKey = "wire", RowKey = "o1", Total = 3.5, Items = 2 },
            TestContext.Current.CancellationToken);

        await using (TphDbContext updater = CreateContext())
        {
            TphOrder order = await updater.Orders.FindAsync(Key("wire", "o1"), TestContext.Current.CancellationToken)
                ?? throw new InvalidOperationException("Order missing.");
            order.Items = 5;
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        FluentTableEntity<TphCustomer, TphOrder>? entity = await FluentRecords().FindAsync("wire", "o1", TestContext.Current.CancellationToken);
        Assert.NotNull(entity);
        Assert.Equal("TphOrder", entity.GetDiscriminatorType());

        string description = entity.SwitchCase<string>(
            case1: c => $"customer:{c.Name}",
            case2: o => $"order:{o.Items}:{o.Total}");
        Assert.Equal("order:5:3.5", description);
    }

    [Fact]
    public async Task EfCoreWrite_IsReadBackByFluentSwitchCaseWithConcreteTypes()
    {
        await EnsureSchemaAsync();

        await using (TphDbContext writer = CreateContext())
        {
            await writer.Records.AddRangeAsync(
                [
                    new TphCustomer { PartitionKey = "ef", RowKey = "c1", Name = "Alice", Credit = 7 },
                    new TphOrder { PartitionKey = "ef", RowKey = "o1", Total = 99.9, Items = 4 }
                ],
                TestContext.Current.CancellationToken);
            Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        TableSet<FluentTableEntity<TphCustomer, TphOrder>> fluent = FluentRecords();

        FluentTableEntity<TphCustomer, TphOrder>? customerEntity = await fluent.FindAsync("ef", "c1", TestContext.Current.CancellationToken);
        Assert.NotNull(customerEntity);
        Assert.Equal("TphCustomer", customerEntity.GetDiscriminatorType());
        Assert.Equal(
            "customer:Alice:7",
            customerEntity.SwitchCase<string>(
                case1: c => $"customer:{c.Name}:{c.Credit}",
                case2: o => $"order:{o.Items}"));

        FluentTableEntity<TphCustomer, TphOrder>? orderEntity = await fluent.FindAsync("ef", "o1", TestContext.Current.CancellationToken);
        Assert.NotNull(orderEntity);
        Assert.Equal("TphOrder", orderEntity.GetDiscriminatorType());
        Assert.Equal(
            "order:4:99.9",
            orderEntity.SwitchCase<string>(
                case1: c => $"customer:{c.Name}:{c.Credit}",
                case2: o => $"order:{o.Items}:{o.Total}"));
    }

    private TphAttributeOnlyDbContext CreateAttributeOnlyContext()
    {
        DbContextOptions<TphAttributeOnlyDbContext> options = new DbContextOptionsBuilder<TphAttributeOnlyDbContext>()
            .UseTableStorage(azuriteFixture.ConnectionString)
            .Options;

        return new TphAttributeOnlyDbContext(options);
    }

    [Fact]
    public async Task AttributeDrivenRowKeyDiscriminator_WithoutOnModelCreating_RoundTripsCrudAndQueries()
    {
        string userPartition = $"user-{_tableSuffix}";

        await using (TphAttributeOnlyDbContext schema = CreateAttributeOnlyContext())
        {
            await schema.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            await using (TphAttributeOnlyDbContext writer = CreateAttributeOnlyContext())
            {
                await writer.RowKeyAttrRecords.AddRangeAsync(
                    [
                        new TphRowKeyProfile { PartitionKey = userPartition, RowKey = "PROFILE", DisplayName = "Alice", UpdatedBy = "init" },
                        new TphRowKeySettings { PartitionKey = userPartition, RowKey = "SETTINGS", DarkMode = true, UpdatedBy = "init" }
                    ],
                    TestContext.Current.CancellationToken);
                Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            TableClient rawTable = new(azuriteFixture.ConnectionString, nameof(TphAttributeOnlyDbContext.RowKeyAttrRecords));
            Response<TableEntity> rawProfile = await rawTable.GetEntityAsync<TableEntity>(userPartition, "PROFILE", cancellationToken: TestContext.Current.CancellationToken);
            Assert.False(rawProfile.Value.ContainsKey("$type"));
            Assert.Equal("Alice", rawProfile.Value["DisplayName"]);

            await using (TphAttributeOnlyDbContext reader = CreateAttributeOnlyContext())
            {
                List<TphRowKeyBaseRecord> all = await reader.RowKeyAttrRecords
                    .Where(r => r.PartitionKey == userPartition)
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.Equal(2, all.Count);
                Assert.Equal("Alice", Assert.IsType<TphRowKeyProfile>(all.Single(r => r.RowKey == "PROFILE")).DisplayName);
                Assert.True(Assert.IsType<TphRowKeySettings>(all.Single(r => r.RowKey == "SETTINGS")).DarkMode);

                TphRowKeyProfile foundProfile = Assert.IsType<TphRowKeyProfile>(
                    await reader.RowKeyAttrRecords.FindAsync(Key(userPartition, "PROFILE"), TestContext.Current.CancellationToken));
                Assert.Equal("Alice", foundProfile.DisplayName);

                TphRowKeySettings foundSettings = Assert.IsType<TphRowKeySettings>(
                    await reader.RowKeyAttrRecords.FindAsync(Key(userPartition, "SETTINGS"), TestContext.Current.CancellationToken));
                Assert.True(foundSettings.DarkMode);

                List<TphRowKeyProfile> profiles = await reader.RowKeyAttrRecords
                    .OfType<TphRowKeyProfile>()
                    .Where(p => p.PartitionKey == userPartition)
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.Equal("Alice", Assert.Single(profiles).DisplayName);

                List<TphRowKeySettings> settings = await reader.RowKeyAttrRecords
                    .OfType<TphRowKeySettings>()
                    .Where(s => s.PartitionKey == userPartition)
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.True(Assert.Single(settings).DarkMode);
            }

            await using (TphAttributeOnlyDbContext updater = CreateAttributeOnlyContext())
            {
                TphRowKeyProfile profile = await updater.RowKeyAttrRecords
                    .OfType<TphRowKeyProfile>()
                    .SingleAsync(p => p.PartitionKey == userPartition, TestContext.Current.CancellationToken);
                profile.DisplayName = "Alice Updated";
                Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using (TphAttributeOnlyDbContext remover = CreateAttributeOnlyContext())
            {
                TphRowKeySettings settings = await remover.RowKeyAttrRecords
                    .OfType<TphRowKeySettings>()
                    .SingleAsync(s => s.PartitionKey == userPartition, TestContext.Current.CancellationToken);
                remover.RowKeyAttrRecords.Remove(settings);
                Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using TphAttributeOnlyDbContext verifier = CreateAttributeOnlyContext();
            Assert.Null(await verifier.RowKeyAttrRecords.FindAsync(Key(userPartition, "SETTINGS"), TestContext.Current.CancellationToken));
            TphRowKeyBaseRecord remaining = await verifier.RowKeyAttrRecords.FindAsync(Key(userPartition, "PROFILE"), TestContext.Current.CancellationToken)
                ?? throw new InvalidOperationException("Profile missing.");
            Assert.Equal("Alice Updated", Assert.IsType<TphRowKeyProfile>(remaining).DisplayName);
        }
        finally
        {
            await using TphAttributeOnlyDbContext cleanup = CreateAttributeOnlyContext();
            await cleanup.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AttributeDrivenDbSetDerivedTypes_WithoutOnModelCreating_RoundTripsCrudAndOfType()
    {
        string partition = $"prop-{_tableSuffix}";

        await using (TphAttributeOnlyDbContext schema = CreateAttributeOnlyContext())
        {
            await schema.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        try
        {
            await using (TphAttributeOnlyDbContext writer = CreateAttributeOnlyContext())
            {
                await writer.PropAttrRecords.AddRangeAsync(
                    [
                        new TphPropAttrCustomer { PartitionKey = partition, RowKey = "c1", Name = "Bob" },
                        new TphPropAttrOrder { PartitionKey = partition, RowKey = "o1", Total = 19.5 }
                    ],
                    TestContext.Current.CancellationToken);
                Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            TableClient rawTable = new(azuriteFixture.ConnectionString, nameof(TphAttributeOnlyDbContext.PropAttrRecords));
            Response<TableEntity> rawCustomer = await rawTable.GetEntityAsync<TableEntity>(partition, "c1", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("cust-v1", rawCustomer.Value["$type"]);

            Response<TableEntity> rawOrder = await rawTable.GetEntityAsync<TableEntity>(partition, "o1", cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("ord-v1", rawOrder.Value["$type"]);

            await using (TphAttributeOnlyDbContext reader = CreateAttributeOnlyContext())
            {
                List<TphPropAttrCustomer> customers = await reader.PropAttrRecords
                    .OfType<TphPropAttrCustomer>()
                    .Where(c => c.PartitionKey == partition)
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.Equal("Bob", Assert.Single(customers).Name);

                List<TphPropAttrOrder> orders = await reader.PropAttrRecords
                    .OfType<TphPropAttrOrder>()
                    .Where(o => o.PartitionKey == partition)
                    .ToListAsync(TestContext.Current.CancellationToken);
                Assert.Equal(19.5, Assert.Single(orders).Total);
            }

            await using (TphAttributeOnlyDbContext updater = CreateAttributeOnlyContext())
            {
                TphPropAttrOrder order = await updater.PropAttrRecords
                    .OfType<TphPropAttrOrder>()
                    .SingleAsync(o => o.PartitionKey == partition, TestContext.Current.CancellationToken);
                order.Total = 25.0;
                Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using (TphAttributeOnlyDbContext remover = CreateAttributeOnlyContext())
            {
                TphPropAttrCustomer customer = await remover.PropAttrRecords
                    .OfType<TphPropAttrCustomer>()
                    .SingleAsync(c => c.PartitionKey == partition, TestContext.Current.CancellationToken);
                remover.PropAttrRecords.Remove(customer);
                Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using TphAttributeOnlyDbContext verifier = CreateAttributeOnlyContext();
            Assert.Null(await verifier.PropAttrRecords.FindAsync(Key(partition, "c1"), TestContext.Current.CancellationToken));
            TphPropAttrBaseRecord remaining = await verifier.PropAttrRecords.FindAsync(Key(partition, "o1"), TestContext.Current.CancellationToken)
                ?? throw new InvalidOperationException("Order missing.");
            Assert.Equal(25.0, Assert.IsType<TphPropAttrOrder>(remaining).Total);
        }
        finally
        {
            await using TphAttributeOnlyDbContext cleanup = CreateAttributeOnlyContext();
            await cleanup.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }
}
