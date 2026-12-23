using System.Globalization;
using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.EntityFrameworkCore;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests;

[TableDerivedType<PolyCustomer>]
[TableDerivedType<PolyOrder>]
public abstract partial class PolyBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomer : PolyBaseRecord
{
    public string? Name { get; set; }
    public int Credit { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyOrder : PolyBaseRecord
{
    public double Total { get; set; }
    public int Items { get; set; }
}

[TableContext]
public partial class PolyTableContext
{
    public TableSet<PolyBaseRecord> Records { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
[TableDerivedType<PolyPartitionCustomer>]
[TableDerivedType<PolyPartitionOrder>]
public abstract partial class PolyPartitionBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyPartitionCustomer : PolyPartitionBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyPartitionOrder : PolyPartitionBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyPartitionContext
{
    public TableSet<PolyPartitionBaseRecord> PartitionRecords { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<PolyRowKeyCustomer>]
[TableDerivedType<PolyRowKeyOrder>]
public abstract partial class PolyRowKeyBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyRowKeyCustomer : PolyRowKeyBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyRowKeyOrder : PolyRowKeyBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyRowKeyContext
{
    public TableSet<PolyRowKeyBaseRecord> RowKeyRecords { get; set; }
}

[TableDiscriminator("CustomKind")]
[TableDerivedType<PolyCustomKindCustomer>("custom_val")]
[TableDerivedType<PolyCustomKindOrder>("order_val")]
public abstract partial class PolyCustomKindBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomKindCustomer : PolyCustomKindBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomKindOrder : PolyCustomKindBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyCustomKindContext
{
    public TableSet<PolyCustomKindBaseRecord> CustomKindRecords { get; set; }
}

[TableDerivedType<PolyTrackedNote>]
public abstract partial class PolyTrackedBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(TrackChanges = true, PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyTrackedNote : PolyTrackedBaseRecord
{
    public partial string? Text { get; set; }
    public partial string? Owner { get; set; }
}

[TableContext]
public partial class PolyTrackedContext
{
    public TableSet<PolyTrackedBaseRecord> TrackedRecords { get; set; }
}

public sealed class PolyEfDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<PolyBaseRecord> Records => Set<PolyBaseRecord>();
}

[Collection("Azurite Collection")]
public sealed class PolymorphicTableSetTests(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private const string PartitionA = "tenant-a";
    private const string PartitionB = "tenant-b";

    private readonly List<ServiceProvider> _providers = [];

    private PolyTableContext Poly { get; set; } = null!;
    private PolyPartitionContext Partition { get; set; } = null!;
    private PolyRowKeyContext RowKeyed { get; set; } = null!;
    private PolyCustomKindContext CustomKind { get; set; } = null!;
    private PolyTrackedContext Tracked { get; set; } = null!;

    private string ConnectionString => azuriteFixture.ConnectionString;

    public async ValueTask InitializeAsync()
    {
        Poly = Resolve<PolyTableContext>(s => s.AddPolyTableContext(ConnectionString, configure: ConfigureTables));
        Partition = Resolve<PolyPartitionContext>(s => s.AddPolyPartitionContext(ConnectionString, configure: ConfigureTables));
        RowKeyed = Resolve<PolyRowKeyContext>(s => s.AddPolyRowKeyContext(ConnectionString, configure: ConfigureTables));
        CustomKind = Resolve<PolyCustomKindContext>(s => s.AddPolyCustomKindContext(ConnectionString, configure: ConfigureTables));
        Tracked = Resolve<PolyTrackedContext>(s => s.AddPolyTrackedContext(ConnectionString, configure: ConfigureChangesOnly));

        await WipeAllTablesAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await WipeAllTablesAsync();

        foreach (ServiceProvider provider in _providers)
        {
            await provider.DisposeAsync();
        }
    }

    private static void ConfigureTables(TableOptions options)
    {
        options.CreateTableIfNotExists = CreateIfNotExistsMode.Once;
    }

    private static void ConfigureChangesOnly(TableOptions options)
    {
        options.CreateTableIfNotExists = CreateIfNotExistsMode.Once;
        options.ChangesOnly = true;
    }

    private T Resolve<T>(Action<IServiceCollection> register) where T : notnull
    {
        ServiceCollection services = new();
        register(services);
        ServiceProvider provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<T>();
    }

    private async Task WipeAllTablesAsync()
    {
        await Poly.Records.Where(_ => true).BatchDeleteAsync(TestContext.Current.CancellationToken);
        await Partition.PartitionRecords.Where(_ => true).BatchDeleteAsync(TestContext.Current.CancellationToken);
        await RowKeyed.RowKeyRecords.Where(_ => true).BatchDeleteAsync(TestContext.Current.CancellationToken);
        await CustomKind.CustomKindRecords.Where(_ => true).BatchDeleteAsync(TestContext.Current.CancellationToken);
        await Tracked.TrackedRecords.Where(_ => true).BatchDeleteAsync(TestContext.Current.CancellationToken);
    }

    private TableClient RawTable(string tableName) => new(ConnectionString, tableName);

    private PolyEfDbContext CreateEfContext()
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(ConnectionString)
            .Options;

        return new PolyEfDbContext(options);
    }

    private static PolyCustomer NewCustomer(string partition, string rowKey, string name, int credit) => new()
    {
        PartitionKey = partition,
        RowKey = rowKey,
        Name = name,
        Credit = credit,
        CreatedBy = "test",
    };

    private static PolyOrder NewOrder(string partition, string rowKey, double total, int items) => new()
    {
        PartitionKey = partition,
        RowKey = rowKey,
        Total = total,
        Items = items,
        CreatedBy = "test",
    };

    private static string Describe(PolyBaseRecord record) => record switch
    {
        PolyCustomer customer => $"customer:{customer.PartitionKey}/{customer.RowKey}:{customer.Name}:{customer.Credit}:{customer.CreatedBy}",
        PolyOrder order => $"order:{order.PartitionKey}/{order.RowKey}:{order.Total.ToString(CultureInfo.InvariantCulture)}:{order.Items}:{order.CreatedBy}",
        _ => throw new InvalidOperationException($"Unexpected type '{record.GetType().Name}'."),
    };

    private static async Task<List<T>> CollectAsync<T>(IAsyncEnumerable<T> source, CancellationToken cancellationToken)
    {
        List<T> items = [];
        await foreach (T item in source.WithCancellation(cancellationToken))
        {
            items.Add(item);
        }

        return items;
    }

    private Task SeedMixedAsync()
        => Poly.Records.BulkInsertAsync(
            [
                NewCustomer(PartitionA, "c1", "Alice", 100),
                NewOrder(PartitionA, "o1", 42.5, 3),
                NewCustomer(PartitionB, "c2", "Bob", 5),
                NewOrder(PartitionB, "o2", 7, 1),
            ],
            TestContext.Current.CancellationToken);

    [Fact]
    public async Task AddGetAndTryGet_ReturnConcreteTypesWithDerivedPropertiesPreserved()
    {
        TableSet<PolyBaseRecord> records = Poly.Records;
        await records.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100), TestContext.Current.CancellationToken);
        await records.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3), TestContext.Current.CancellationToken);

        PolyCustomer customer = Assert.IsType<PolyCustomer>(await records.GetEntityAsync(PartitionA, "c1", TestContext.Current.CancellationToken));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(100, customer.Credit);
        Assert.Equal("test", customer.CreatedBy);

        PolyOrder order = Assert.IsType<PolyOrder>(await records.GetEntityOrDefaultAsync(PartitionA, "o1", TestContext.Current.CancellationToken));
        Assert.Equal(42.5, order.Total);
        Assert.Equal(3, order.Items);
        Assert.Equal("test", order.CreatedBy);

        (bool found, PolyBaseRecord? tried) = await records.TryGetEntityAsync(PartitionA, "o1", TestContext.Current.CancellationToken);
        Assert.True(found);
        Assert.IsType<PolyOrder>(tried);

        (bool missing, _) = await records.TryGetEntityAsync(PartitionA, "missing", TestContext.Current.CancellationToken);
        Assert.False(missing);
        Assert.Null(await records.GetEntityOrDefaultAsync(PartitionA, "missing", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<RequestFailedException>(() => records.GetEntityAsync(PartitionA, "missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task QueryAsync_MaterializesEachRowAsItsDerivedType_ForSwitchPatternMatching()
    {
        await SeedMixedAsync();

        List<PolyBaseRecord> all = await CollectAsync(Poly.Records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        List<string> described = [.. all.Select(Describe).OrderBy(x => x, StringComparer.Ordinal)];

        Assert.Equal(
            [
                "customer:tenant-a/c1:Alice:100:test",
                "customer:tenant-b/c2:Bob:5:test",
                "order:tenant-a/o1:42.5:3:test",
                "order:tenant-b/o2:7:1:test",
            ],
            described);
    }

    [Fact]
    public async Task UpdateEntityAsync_PreservesDerivedTypeAndProperties()
    {
        TableSet<PolyBaseRecord> records = Poly.Records;
        await records.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100), TestContext.Current.CancellationToken);

        PolyCustomer customer = Assert.IsType<PolyCustomer>(await records.GetEntityAsync(PartitionA, "c1", TestContext.Current.CancellationToken));
        customer.Name = "Alicia";
        await records.UpdateEntityAsync(customer, TestContext.Current.CancellationToken);

        PolyCustomer updated = Assert.IsType<PolyCustomer>(await records.GetEntityAsync(PartitionA, "c1", TestContext.Current.CancellationToken));
        Assert.Equal("Alicia", updated.Name);
        Assert.Equal(100, updated.Credit);

        Response<TableEntity> raw = await RawTable("Records").GetEntityAsync<TableEntity>(PartitionA, "c1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("PolyCustomer", raw.Value["$type"]);
    }

    [Fact]
    public async Task UpsertEntityAsync_CreatesAndReplacesDerivedEntity()
    {
        TableSet<PolyBaseRecord> records = Poly.Records;

        await records.UpsertEntityAsync(NewOrder(PartitionA, "o1", 1.5, 1), TestContext.Current.CancellationToken);
        await records.UpsertEntityAsync(NewOrder(PartitionA, "o1", 2.5, 4), TestContext.Current.CancellationToken);

        PolyOrder order = Assert.IsType<PolyOrder>(await records.GetEntityAsync(PartitionA, "o1", TestContext.Current.CancellationToken));
        Assert.Equal(2.5, order.Total);
        Assert.Equal(4, order.Items);

        Response<TableEntity> raw = await RawTable("Records").GetEntityAsync<TableEntity>(PartitionA, "o1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("PolyOrder", raw.Value["$type"]);
    }

    [Fact]
    public async Task DeleteEntityAsync_RemovesOnlyTheTargetedRow()
    {
        TableSet<PolyBaseRecord> records = Poly.Records;
        await records.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100), TestContext.Current.CancellationToken);
        await records.AddEntityAsync(NewCustomer(PartitionB, "c2", "Bob", 5), TestContext.Current.CancellationToken);
        await records.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3), TestContext.Current.CancellationToken);

        PolyBaseRecord customer = await records.GetEntityOrDefaultAsync(PartitionA, "c1", TestContext.Current.CancellationToken) ?? throw new InvalidOperationException("Entity missing.");
        await records.DeleteEntityAsync(customer, TestContext.Current.CancellationToken);
        await records.DeleteEntityAsync(PartitionA, "o1", TestContext.Current.CancellationToken);

        Assert.Null(await records.GetEntityOrDefaultAsync(PartitionA, "c1", TestContext.Current.CancellationToken));
        Assert.Null(await records.GetEntityOrDefaultAsync(PartitionA, "o1", TestContext.Current.CancellationToken));
        Assert.IsType<PolyCustomer>(await records.GetEntityOrDefaultAsync(PartitionB, "c2", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BulkInsertUpdateUpsertDelete_WithMixedDerivedTypesInSingleCall()
    {
        TableSet<PolyBaseRecord> records = Poly.Records;
        PolyCustomer alice = NewCustomer(PartitionA, "c1", "Alice", 100);
        PolyOrder order = NewOrder(PartitionA, "o1", 42.5, 3);
        PolyCustomer bob = NewCustomer(PartitionB, "c2", "Bob", 5);
        PolyOrder second = NewOrder(PartitionB, "o2", 7, 1);

        await records.BulkInsertAsync([alice, order, bob, second], TestContext.Current.CancellationToken);
        List<PolyBaseRecord> inserted = await CollectAsync(records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal(4, inserted.Count);
        Assert.Equal(2, inserted.OfType<PolyCustomer>().Count());
        Assert.Equal(2, inserted.OfType<PolyOrder>().Count());

        alice.Name = "Alicia";
        order.Total = 50;
        bob.Credit = 6;
        second.Items = 2;
        await records.BulkUpdateAsync([alice, order, bob, second], TestContext.Current.CancellationToken);

        Assert.Equal("Alicia", Assert.IsType<PolyCustomer>(await records.GetEntityAsync(PartitionA, "c1", TestContext.Current.CancellationToken)).Name);
        Assert.Equal(50.0, Assert.IsType<PolyOrder>(await records.GetEntityAsync(PartitionA, "o1", TestContext.Current.CancellationToken)).Total);
        Assert.Equal(6, Assert.IsType<PolyCustomer>(await records.GetEntityAsync(PartitionB, "c2", TestContext.Current.CancellationToken)).Credit);
        Assert.Equal(2, Assert.IsType<PolyOrder>(await records.GetEntityAsync(PartitionB, "o2", TestContext.Current.CancellationToken)).Items);

        PolyOrder third = NewOrder(PartitionB, "o3", 1, 1);
        PolyCustomer aliceAgain = NewCustomer(PartitionA, "c1", "Alice II", 1);
        await records.BulkUpsertAsync([aliceAgain, third], TestContext.Current.CancellationToken);

        List<PolyBaseRecord> upserted = await CollectAsync(records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal(5, upserted.Count);
        Assert.Equal("Alice II", Assert.IsType<PolyCustomer>(upserted.Single(r => r.RowKey == "c1")).Name);

        await records.BulkDeleteAsync([bob, second, third], TestContext.Current.CancellationToken);

        List<PolyBaseRecord> remaining = await CollectAsync(records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal(2, remaining.Count);
        Assert.IsType<PolyCustomer>(remaining.Single(r => r.RowKey == "c1"));
        Assert.IsType<PolyOrder>(remaining.Single(r => r.RowKey == "o1"));
    }

    [Fact]
    public async Task OfType_Where_ReturnsOnlyMatchingDerivedType()
    {
        await SeedMixedAsync();

        List<PolyCustomer> alices = await Poly.Records.OfType<PolyCustomer>()
            .Where(c => c.Name == "Alice")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal("c1", Assert.Single(alices).RowKey);
    }

    [Fact]
    public async Task OfType_SelectFields_ReturnsRequestedFieldsOnly()
    {
        await SeedMixedAsync();

        List<PolyCustomer> customers = await Poly.Records.OfType<PolyCustomer>()
            .SelectFields(c => new { c.Name })
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Alice", "Bob"], customers.Select(c => c.Name).OrderBy(n => n, StringComparer.Ordinal));
        Assert.All(customers, c => Assert.Equal(0, c.Credit));
    }

    [Fact]
    public async Task OfType_Take_LimitsDerivedResults()
    {
        await SeedMixedAsync();

        List<PolyOrder> taken = await Poly.Records.OfType<PolyOrder>()
            .Take(1)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Single(taken);
    }

    [Fact]
    public async Task OfType_FirstOrDefaultAndSingleOrDefault_ReturnDerivedEntities()
    {
        await SeedMixedAsync();

        PolyOrder? big = await Poly.Records.OfType<PolyOrder>()
            .Where(o => o.Total > 40)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken);
        Assert.Equal("o1", big?.RowKey);

        Assert.Null(await Poly.Records.OfType<PolyOrder>()
            .Where(o => o.Total > 1000)
            .FirstOrDefaultAsync(TestContext.Current.CancellationToken));

        PolyCustomer? bob = await Poly.Records.OfType<PolyCustomer>()
            .Where(c => c.Name == "Bob")
            .SingleOrDefaultAsync(TestContext.Current.CancellationToken);
        Assert.Equal("c2", bob?.RowKey);
    }

    [Fact]
    public async Task OfType_ExistsIn_RespectsDerivedTypeFilter()
    {
        await SeedMixedAsync();

        List<PolyCustomer> matched = await Poly.Records.OfType<PolyCustomer>()
            .ExistsIn(c => c.RowKey, ["c1", "c2"])
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, matched.Count);

        List<PolyOrder> orderMatches = await Poly.Records.OfType<PolyOrder>()
            .ExistsIn(o => o.RowKey, ["c1"])
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Empty(orderMatches);
    }

    [Fact]
    public async Task OfType_BatchDelete_DeletesOnlyDerivedType()
    {
        await SeedMixedAsync();

        int deleted = await Poly.Records.OfType<PolyCustomer>().BatchDeleteAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, deleted);

        List<PolyBaseRecord> remaining = await CollectAsync(Poly.Records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.Equal(2, remaining.Count);
        Assert.All(remaining, r => Assert.IsType<PolyOrder>(r));
    }

    [Fact]
    public async Task OfType_RuntimeCompilationSelect_ProjectsDerivedType()
    {
        await SeedMixedAsync();

        var projected = await Poly.Records.OfType<PolyCustomer>()
            .Select(c => new { c.Name })
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Alice", "Bob"], projected.Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task PartitionKeyDiscriminator_StoresTypeNameInPartitionKeyAndRoundTrips()
    {
        TableSet<PolyPartitionBaseRecord> records = Partition.PartitionRecords;
        await records.AddEntityAsync(new PolyPartitionCustomer { PartitionKey = "unused", RowKey = "c1", Name = "Alice" }, TestContext.Current.CancellationToken);
        await records.AddEntityAsync(new PolyPartitionOrder { PartitionKey = "unused", RowKey = "o1", Total = 9.5 }, TestContext.Current.CancellationToken);

        Response<TableEntity> raw = await RawTable("PartitionRecords").GetEntityAsync<TableEntity>("PolyPartitionCustomer", "c1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("PolyPartitionCustomer", raw.Value.PartitionKey);
        Assert.False(raw.Value.ContainsKey("$type"));

        PolyPartitionCustomer customer = Assert.IsType<PolyPartitionCustomer>(await records.GetEntityAsync("PolyPartitionCustomer", "c1", TestContext.Current.CancellationToken));
        Assert.Equal("Alice", customer.Name);

        PolyPartitionOrder order = Assert.IsType<PolyPartitionOrder>(await records.GetEntityAsync("PolyPartitionOrder", "o1", TestContext.Current.CancellationToken));
        Assert.Equal(9.5, order.Total);

        PolyPartitionOrder? found = await records.OfType<PolyPartitionOrder>().FirstOrDefaultAsync(TestContext.Current.CancellationToken);
        Assert.Equal("o1", found?.RowKey);
    }

    [Fact]
    public async Task RowKeyDiscriminator_StoresTypeNameInRowKeyAndRoundTrips()
    {
        TableSet<PolyRowKeyBaseRecord> records = RowKeyed.RowKeyRecords;
        await records.AddEntityAsync(new PolyRowKeyCustomer { PartitionKey = PartitionA, RowKey = "unused", Name = "Alice" }, TestContext.Current.CancellationToken);
        await records.AddEntityAsync(new PolyRowKeyOrder { PartitionKey = PartitionA, RowKey = "unused", Total = 9.5 }, TestContext.Current.CancellationToken);

        Response<TableEntity> raw = await RawTable("RowKeyRecords").GetEntityAsync<TableEntity>(PartitionA, "PolyRowKeyCustomer", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("PolyRowKeyCustomer", raw.Value.RowKey);
        Assert.False(raw.Value.ContainsKey("$type"));

        PolyRowKeyCustomer customer = Assert.IsType<PolyRowKeyCustomer>(await records.GetEntityAsync(PartitionA, "PolyRowKeyCustomer", TestContext.Current.CancellationToken));
        Assert.Equal("Alice", customer.Name);

        Assert.Equal(9.5, Assert.IsType<PolyRowKeyOrder>(await records.GetEntityAsync(PartitionA, "PolyRowKeyOrder", TestContext.Current.CancellationToken)).Total);

        List<PolyRowKeyCustomer> customers = await records.OfType<PolyRowKeyCustomer>().ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal("Alice", Assert.Single(customers).Name);
    }

    [Fact]
    public async Task CustomDiscriminatorColumn_UsesConfiguredColumnAndValues()
    {
        TableSet<PolyCustomKindBaseRecord> records = CustomKind.CustomKindRecords;
        await records.AddEntityAsync(new PolyCustomKindCustomer { PartitionKey = PartitionA, RowKey = "c1", Name = "Alice" }, TestContext.Current.CancellationToken);
        await records.AddEntityAsync(new PolyCustomKindOrder { PartitionKey = PartitionA, RowKey = "o1", Total = 9.5 }, TestContext.Current.CancellationToken);

        Response<TableEntity> rawCustomer = await RawTable("CustomKindRecords").GetEntityAsync<TableEntity>(PartitionA, "c1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("custom_val", rawCustomer.Value["CustomKind"]);
        Assert.False(rawCustomer.Value.ContainsKey("$type"));

        Response<TableEntity> rawOrder = await RawTable("CustomKindRecords").GetEntityAsync<TableEntity>(PartitionA, "o1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("order_val", rawOrder.Value["CustomKind"]);

        Assert.Equal("Alice", Assert.IsType<PolyCustomKindCustomer>(await records.GetEntityAsync(PartitionA, "c1", TestContext.Current.CancellationToken)).Name);
        Assert.Equal(9.5, Assert.IsType<PolyCustomKindOrder>(await records.GetEntityAsync(PartitionA, "o1", TestContext.Current.CancellationToken)).Total);

        Assert.Single(await records.OfType<PolyCustomKindOrder>().ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ChangesOnly_TrackedNote_IsChangedFalseAfterReadAndAfterAddOrUpdate()
    {
        TableSet<PolyTrackedBaseRecord> records = Tracked.TrackedRecords;
        PolyTrackedNote note = new() { PartitionKey = PartitionA, RowKey = "n1", Text = "first", Owner = "alice" };

        await records.AddEntityAsync(note, TestContext.Current.CancellationToken);
        Assert.False(note.IsChanged());

        PolyTrackedNote read = Assert.IsType<PolyTrackedNote>(await records.GetEntityAsync(PartitionA, "n1", TestContext.Current.CancellationToken));
        Assert.False(read.IsChanged());

        List<PolyTrackedBaseRecord> queried = await CollectAsync(records.QueryAsync(TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Assert.False(Assert.IsType<PolyTrackedNote>(Assert.Single(queried)).IsChanged());

        read.Text = "second";
        Assert.True(read.IsChanged());
        await records.UpdateEntityAsync(read, TestContext.Current.CancellationToken);
        Assert.False(read.IsChanged());
    }

    [Fact]
    public async Task ChangesOnly_PartialUpdate_PreservesUntouchedColumnsAndDiscriminatorOnServer()
    {
        TableSet<PolyTrackedBaseRecord> records = Tracked.TrackedRecords;
        await records.AddEntityAsync(new PolyTrackedNote { PartitionKey = PartitionA, RowKey = "n1", Text = "first", Owner = "alice" }, TestContext.Current.CancellationToken);

        PolyTrackedNote note = Assert.IsType<PolyTrackedNote>(await records.GetEntityAsync(PartitionA, "n1", TestContext.Current.CancellationToken));
        note.Text = "second";
        await records.UpdateEntityAsync(note, TestContext.Current.CancellationToken);

        Response<TableEntity> raw = await RawTable("TrackedRecords").GetEntityAsync<TableEntity>(PartitionA, "n1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("second", raw.Value["Text"]);
        Assert.Equal("alice", raw.Value["Owner"]);
        Assert.Equal("PolyTrackedNote", raw.Value["$type"]);

        PolyTrackedNote reloaded = Assert.IsType<PolyTrackedNote>(await records.GetEntityAsync(PartitionA, "n1", TestContext.Current.CancellationToken));
        Assert.Equal("second", reloaded.Text);
        Assert.Equal("alice", reloaded.Owner);
    }

    [Fact]
    public async Task TableSetWrite_IsReadAsConcreteTypesByEfCore()
    {
        await Poly.Records.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100), TestContext.Current.CancellationToken);
        await Poly.Records.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3), TestContext.Current.CancellationToken);

        await using PolyEfDbContext ef = CreateEfContext();
        List<PolyBaseRecord> records = await ef.Records.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, records.Count);

        PolyCustomer customer = Assert.IsType<PolyCustomer>(records.Single(r => r.RowKey == "c1"));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(100, customer.Credit);
        Assert.Equal("test", customer.CreatedBy);

        PolyOrder order = Assert.IsType<PolyOrder>(records.Single(r => r.RowKey == "o1"));
        Assert.Equal(42.5, order.Total);
        Assert.Equal(3, order.Items);
    }

    [Fact]
    public async Task EfCoreWrite_IsReadAsConcreteTypesByTableSet()
    {
        await using (PolyEfDbContext writer = CreateEfContext())
        {
            await writer.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await writer.Records.AddRangeAsync(
                [
                    NewCustomer(PartitionB, "c2", "Bob", 5),
                    NewOrder(PartitionB, "o2", 7, 1),
                ],
                TestContext.Current.CancellationToken);
            Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        PolyCustomer customer = Assert.IsType<PolyCustomer>(await Poly.Records.GetEntityOrDefaultAsync(PartitionB, "c2", TestContext.Current.CancellationToken));
        Assert.Equal("Bob", customer.Name);
        Assert.Equal(5, customer.Credit);

        PolyOrder order = Assert.IsType<PolyOrder>(await Poly.Records.GetEntityOrDefaultAsync(PartitionB, "o2", TestContext.Current.CancellationToken));
        Assert.Equal(7.0, order.Total);
        Assert.Equal(1, order.Items);

        Response<TableEntity> raw = await RawTable("Records").GetEntityAsync<TableEntity>(PartitionB, "c2", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("PolyCustomer", raw.Value["$type"]);
    }

    [Fact]
    public async Task DeleteEntityAsync_ByEntity_WorksInPartitionKeyAndRowKeyDiscriminatorModes()
    {
        PolyPartitionCustomer pkCustomer = new() { PartitionKey = "unused", RowKey = "c1", Name = "Alice" };
        await Partition.PartitionRecords.AddEntityAsync(pkCustomer, TestContext.Current.CancellationToken);

        Assert.NotNull(await Partition.PartitionRecords.GetEntityOrDefaultAsync(nameof(PolyPartitionCustomer), "c1", TestContext.Current.CancellationToken));

        await Partition.PartitionRecords.DeleteEntityAsync(pkCustomer, TestContext.Current.CancellationToken);
        Assert.Null(await Partition.PartitionRecords.GetEntityOrDefaultAsync(nameof(PolyPartitionCustomer), "c1", TestContext.Current.CancellationToken));

        PolyRowKeyCustomer rkCustomer = new() { PartitionKey = PartitionA, RowKey = "unused", Name = "Bob" };
        await RowKeyed.RowKeyRecords.AddEntityAsync(rkCustomer, TestContext.Current.CancellationToken);

        Assert.NotNull(await RowKeyed.RowKeyRecords.GetEntityOrDefaultAsync(PartitionA, nameof(PolyRowKeyCustomer), TestContext.Current.CancellationToken));

        await RowKeyed.RowKeyRecords.DeleteEntityAsync(rkCustomer, TestContext.Current.CancellationToken);
        Assert.Null(await RowKeyed.RowKeyRecords.GetEntityOrDefaultAsync(PartitionA, nameof(PolyRowKeyCustomer), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task RuntimeCompilations_UpsertAndUpdateAsync_StampsDiscriminatorAndRoundTrips()
    {
        await Poly.Records.UpsertAsync(
            () => new PolyCustomer { PartitionKey = PartitionA, RowKey = "rc1", Name = "Alice", Credit = 25 },
            TestContext.Current.CancellationToken);

        Response<TableEntity> raw = await RawTable("Records").GetEntityAsync<TableEntity>(PartitionA, "rc1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(nameof(PolyCustomer), raw.Value["$type"]);

        PolyCustomer loaded = Assert.IsType<PolyCustomer>(
            await Poly.Records.GetEntityOrDefaultAsync(PartitionA, "rc1", TestContext.Current.CancellationToken));
        Assert.Equal("Alice", loaded.Name);
        Assert.Equal(25, loaded.Credit);

        await Poly.Records.UpdateAsync(
            () => new PolyCustomer { PartitionKey = PartitionA, RowKey = "rc1", Credit = 50 },
            TestContext.Current.CancellationToken);

        PolyCustomer updated = Assert.IsType<PolyCustomer>(
            await Poly.Records.GetEntityOrDefaultAsync(PartitionA, "rc1", TestContext.Current.CancellationToken));
        Assert.Equal("Alice", updated.Name);
        Assert.Equal(50, updated.Credit);
    }
}
