using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests;

[TableDerivedType<PolyBlobCustomer>]
[TableDerivedType<PolyBlobOrder>]
public abstract partial class PolyBlobBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;

    [JsonIgnore]
    public ETag ETag { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobCustomer : PolyBlobBase
{
    [Tag]
    public string? Region { get; set; }
    public string? Name { get; set; }
    public int Credit { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobOrder : PolyBlobBase
{
    [Tag]
    public string? Region { get; set; }
    public double Total { get; set; }
    public int Items { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
[TableDerivedType<PolyBlobPartitionCustomer>]
[TableDerivedType<PolyBlobPartitionOrder>]
public abstract partial class PolyBlobPartitionBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobPartitionCustomer : PolyBlobPartitionBase
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobPartitionOrder : PolyBlobPartitionBase
{
    public double Total { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<PolyBlobRowCustomer>]
[TableDerivedType<PolyBlobRowOrder>]
public abstract partial class PolyBlobRowBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobRowCustomer : PolyBlobRowBase
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobRowOrder : PolyBlobRowBase
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyBlobContext
{
    public BlobSet<PolyBlobBase> PolyBlobs { get; set; }
    public AppendBlobSet<PolyBlobBase> PolyAppendBlobs { get; set; }
}

[TableContext]
public partial class PolyBlobDiscriminatorContext
{
    public BlobSet<PolyBlobPartitionBase> PolyPartitionBlobs { get; set; }
    public BlobSet<PolyBlobRowBase> PolyRowBlobs { get; set; }
}

public sealed class PolyBlobEfBlockContext(DbContextOptions<PolyBlobEfBlockContext> options) : DbContext(options)
{
    [BlobContainer("polyblobs")]
    public DbSet<PolyBlobBase> PolyBlobs => Set<PolyBlobBase>();
}

public sealed class PolyBlobEfAppendContext(DbContextOptions<PolyBlobEfAppendContext> options) : DbContext(options)
{
    [AppendBlobContainer("polyefappends")]
    public DbSet<PolyBlobBase> PolyEfAppends => Set<PolyBlobBase>();
}

public sealed class PolyBlobSerializer : IBlobSerializer
{
    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.Web);

    public List<string> Payloads { get; } = [];

    public BinaryData Serialize<T>(string table, T entity) where T : IBlobEntity
    {
        BinaryData data = BinaryData.FromObjectAsJson(entity, s_options);
        Payloads.Add(data.ToString());
        return data;
    }

    public ValueTask<T?> DeserializeAsync<T>(string table, Stream entity, CancellationToken cancellationToken) where T : IBlobEntity
        => JsonSerializer.DeserializeAsync<T>(entity, s_options, cancellationToken);
}

[Collection("Azurite Collection")]
public sealed class PolymorphicBlobSetTests(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private const string PartitionA = "tenant-a";
    private const string PartitionB = "tenant-b";

    private static readonly string[] s_containers =
    [
        "polyblobs",
        "polyappendblobs",
        "polypartitionblobs",
        "polyrowblobs",
        "polyefappends",
    ];

    private readonly List<ServiceProvider> _providers = [];

    private string ConnectionString => azuriteFixture.ConnectionString;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync() => await WipeAllAsync();

    public async ValueTask DisposeAsync()
    {
        await WipeAllAsync();

        foreach (ServiceProvider provider in _providers)
        {
            await provider.DisposeAsync();
        }
    }

    private T Resolve<T>(Action<IServiceCollection> register) where T : notnull
    {
        ServiceCollection services = new();
        register(services);
        ServiceProvider provider = services.BuildServiceProvider();
        _providers.Add(provider);
        return provider.GetRequiredService<T>();
    }

    private PolyBlobContext ResolveBlobs(bool useTags, IBlobSerializer? serializer = null, bool enableRuntimeCompilation = true)
        => Resolve<PolyBlobContext>(s => s.AddPolyBlobContext(ConnectionString, configureBlobs: options =>
        {
            options.UseTags = useTags;
            options.CreateContainerIfNotExists = CreateIfNotExistsMode.Once;
            if (enableRuntimeCompilation)
            {
                options.EnableCompilationAtRuntime();
            }

            if (serializer is not null)
            {
                options.Serializer = serializer;
            }
        }));

    private PolyBlobDiscriminatorContext ResolveDiscriminators(bool useTags)
        => Resolve<PolyBlobDiscriminatorContext>(s => s.AddPolyBlobDiscriminatorContext(ConnectionString, configureBlobs: options =>
        {
            options.UseTags = useTags;
            options.CreateContainerIfNotExists = CreateIfNotExistsMode.Once;
            options.EnableCompilationAtRuntime();
        }));

    private PolyBlobEfBlockContext CreateEfBlockContext()
    {
        DbContextOptions<PolyBlobEfBlockContext> options = new DbContextOptionsBuilder<PolyBlobEfBlockContext>()
            .UseBlobStorage(ConnectionString)
            .Options;

        return new PolyBlobEfBlockContext(options);
    }

    private PolyBlobEfAppendContext CreateEfAppendContext()
    {
        DbContextOptions<PolyBlobEfAppendContext> options = new DbContextOptionsBuilder<PolyBlobEfAppendContext>()
            .UseBlobStorage(ConnectionString)
            .Options;

        return new PolyBlobEfAppendContext(options);
    }

    private async Task WipeAllAsync()
    {
        BlobServiceClient serviceClient = new(ConnectionString);
        foreach (string containerName in s_containers)
        {
            BlobContainerClient container = serviceClient.GetBlobContainerClient(containerName);
            try
            {
                await foreach (BlobItem blob in container.GetBlobsAsync(cancellationToken: Ct))
                {
                    await container.DeleteBlobIfExistsAsync(blob.Name, cancellationToken: Ct);
                }
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Container does not exist yet.
            }
        }
    }

    private static PolyBlobCustomer NewCustomer(string partition, string rowKey, string name, int credit, string region) => new()
    {
        PartitionKey = partition,
        RowKey = rowKey,
        Name = name,
        Credit = credit,
        Region = region,
    };

    private static PolyBlobOrder NewOrder(string partition, string rowKey, double total, int items, string region) => new()
    {
        PartitionKey = partition,
        RowKey = rowKey,
        Total = total,
        Items = items,
        Region = region,
    };

    private static object?[] Key(string partitionKey, string rowKey) => [partitionKey, rowKey];

    private static string Describe(PolyBlobBase blob) => blob switch
    {
        PolyBlobCustomer customer => $"customer:{customer.PartitionKey}/{customer.RowKey}:{customer.Name}:{customer.Credit}:{customer.Region}",
        PolyBlobOrder order => $"order:{order.PartitionKey}/{order.RowKey}:{order.Total.ToString(CultureInfo.InvariantCulture)}:{order.Items}:{order.Region}",
        _ => throw new InvalidOperationException($"Unexpected type '{blob.GetType().Name}'."),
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

    private static async Task SeedAsync<TClient>(BaseBlobSet<PolyBlobBase, TClient> set)
        where TClient : BlobBaseClient
    {
        await set.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100, "north"), Ct);
        await set.AddEntityAsync(NewCustomer(PartitionB, "c2", "Bob", 5, "south"), Ct);
        await set.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3, "north"), Ct);
        await set.AddEntityAsync(NewOrder(PartitionB, "o2", 7, 1, "south"), Ct);
    }

    private static async Task CrudAsync<TClient>(BaseBlobSet<PolyBlobBase, TClient> set)
        where TClient : BlobBaseClient
    {
        await set.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100, "north"), Ct);
        await set.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3, "north"), Ct);

        PolyBlobCustomer customer = Assert.IsType<PolyBlobCustomer>(await set.GetEntityAsync(PartitionA, "c1", Ct));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(100, customer.Credit);
        Assert.Equal("north", customer.Region);

        PolyBlobOrder order = Assert.IsType<PolyBlobOrder>(await set.GetEntityOrDefaultAsync(PartitionA, "o1", Ct));
        Assert.Equal(42.5, order.Total);
        Assert.Equal(3, order.Items);

        (bool found, PolyBlobBase? tried) = await set.TryGetEntityAsync(PartitionA, "o1", Ct);
        Assert.True(found);
        Assert.IsType<PolyBlobOrder>(tried);

        (bool missing, _) = await set.TryGetEntityAsync(PartitionA, "missing", Ct);
        Assert.False(missing);
        Assert.Null(await set.GetEntityOrDefaultAsync(PartitionA, "missing", Ct));

        List<string> described = [.. (await CollectAsync(set.QueryAsync(Ct), Ct)).Select(Describe).OrderBy(x => x, StringComparer.Ordinal)];
        Assert.Equal(
            [
                "customer:tenant-a/c1:Alice:100:north",
                "order:tenant-a/o1:42.5:3:north",
            ],
            described);

        customer.Name = "Alicia";
        await set.UpdateEntityAsync(customer, Ct);
        Assert.Equal("Alicia", Assert.IsType<PolyBlobCustomer>(await set.GetEntityAsync(PartitionA, "c1", Ct)).Name);

        order.Total = 50;
        await set.UpsertEntityAsync(order, Ct);
        await set.UpsertEntityAsync(NewOrder(PartitionB, "o2", 7, 1, "south"), Ct);
        Assert.Equal(50.0, Assert.IsType<PolyBlobOrder>(await set.GetEntityAsync(PartitionA, "o1", Ct)).Total);
        Assert.Equal(1, Assert.IsType<PolyBlobOrder>(await set.GetEntityAsync(PartitionB, "o2", Ct)).Items);

        await set.DeleteEntityAsync(customer, Ct);
        await set.DeleteEntityAsync(PartitionA, "o1", Ct);

        Assert.Null(await set.GetEntityOrDefaultAsync(PartitionA, "c1", Ct));
        Assert.Null(await set.GetEntityOrDefaultAsync(PartitionA, "o1", Ct));
        Assert.IsType<PolyBlobOrder>(await set.GetEntityOrDefaultAsync(PartitionB, "o2", Ct));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public Task Crud_MixedDerivedTypes_RoundTripsAndKeepsDerivedProperties(bool useTags, bool append)
    {
        PolyBlobContext context = ResolveBlobs(useTags);

        return append
            ? CrudAsync(context.PolyAppendBlobs)
            : CrudAsync(context.PolyBlobs);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task OfType_WithTagAndNonTagFilters_ReturnsOnlyDerivedSubtype(bool useTags, bool append)
    {
        PolyBlobContext context = ResolveBlobs(useTags);

        if (append)
        {
            await SeedAsync(context.PolyAppendBlobs);
            await OfTypeFiltersAsync(context.PolyAppendBlobs);
        }
        else
        {
            await SeedAsync(context.PolyBlobs);
            await OfTypeFiltersAsync(context.PolyBlobs);
        }
    }

    private static async Task OfTypeFiltersAsync<TClient>(BaseBlobSet<PolyBlobBase, TClient> set)
        where TClient : BlobBaseClient
    {
        List<PolyBlobCustomer> north = await set.OfType<PolyBlobCustomer>()
            .Where(c => c.Region == "north")
            .ToListAsync(Ct);
        Assert.Equal("c1", Assert.Single(north).RowKey);

        List<PolyBlobCustomer> hybrid = await set.OfType<PolyBlobCustomer>()
            .Where(c => c.Region == "north" && c.Credit > 50)
            .ToListAsync(Ct);
        Assert.Equal("c1", Assert.Single(hybrid).RowKey);

        PolyBlobCustomer? bob = await set.OfType<PolyBlobCustomer>()
            .Where(c => c.Name == "Bob")
            .FirstOrDefaultAsync(Ct);
        Assert.Equal("c2", bob?.RowKey);

        PolyBlobOrder? big = await set.OfType<PolyBlobOrder>()
            .Where(o => o.Total > 40)
            .FirstOrDefaultAsync(Ct);
        Assert.Equal("o1", big?.RowKey);

        Assert.Equal(2, (await set.OfType<PolyBlobOrder>().ToListAsync(Ct)).Count);
    }

    [Fact]
    public async Task OfType_WithoutRuntimeCompilation_SupportsUnfilteredAndSimpleTagQueries()
    {
        PolyBlobContext context = ResolveBlobs(useTags: true, enableRuntimeCompilation: false);
        await SeedAsync(context.PolyBlobs);

        List<PolyBlobCustomer> north = await context.PolyBlobs.OfType<PolyBlobCustomer>()
            .Where(c => c.Region == "north")
            .ToListAsync(Ct);
        Assert.Equal("c1", Assert.Single(north).RowKey);

        List<PolyBlobOrder> orders = await context.PolyBlobs.OfType<PolyBlobOrder>().ToListAsync(Ct);
        Assert.Equal(2, orders.Count);

        int deleted = await context.PolyBlobs.OfType<PolyBlobOrder>()
            .Where(o => o.Region == "north")
            .BatchDeleteAsync(Ct);
        Assert.Equal(1, deleted);
        Assert.Equal("o2", Assert.Single(await context.PolyBlobs.OfType<PolyBlobOrder>().ToListAsync(Ct)).RowKey);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task OfType_BatchDelete_LeavesSiblingSubtypeUntouched(bool useTags, bool append)
    {
        PolyBlobContext context = ResolveBlobs(useTags);

        if (append)
        {
            await SeedAsync(context.PolyAppendBlobs);
            await BatchDeleteOrdersAsync(context.PolyAppendBlobs);
        }
        else
        {
            await SeedAsync(context.PolyBlobs);
            await BatchDeleteOrdersAsync(context.PolyBlobs);
        }
    }

    private static async Task BatchDeleteOrdersAsync<TClient>(BaseBlobSet<PolyBlobBase, TClient> set)
        where TClient : BlobBaseClient
    {
        int deleted = await set.OfType<PolyBlobOrder>()
            .Where(o => o.Region == "north")
            .BatchDeleteAsync(Ct);
        Assert.Equal(1, deleted);

        List<PolyBlobBase> remaining = await CollectAsync(set.QueryAsync(Ct), Ct);
        Assert.Equal(3, remaining.Count);
        Assert.Equal(2, remaining.OfType<PolyBlobCustomer>().Count());
        Assert.Equal("o2", Assert.Single(remaining.OfType<PolyBlobOrder>()).RowKey);

        int ordersDeleted = await set.OfType<PolyBlobOrder>().BatchDeleteAsync(Ct);
        Assert.Equal(1, ordersDeleted);

        List<PolyBlobBase> customersOnly = await CollectAsync(set.QueryAsync(Ct), Ct);
        Assert.Equal(2, customersOnly.Count);
        Assert.All(customersOnly, b => Assert.IsType<PolyBlobCustomer>(b));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PartitionKeyDiscriminator_StoresTypeInPartitionKeyAndRoundTrips(bool useTags)
    {
        BlobSet<PolyBlobPartitionBase> set = ResolveDiscriminators(useTags).PolyPartitionBlobs;

        await set.AddEntityAsync(new PolyBlobPartitionCustomer { PartitionKey = "unused", RowKey = "c1", Name = "Alice" }, Ct);
        await set.AddEntityAsync(new PolyBlobPartitionOrder { PartitionKey = "unused", RowKey = "o1", Total = 9.5 }, Ct);

        PolyBlobPartitionCustomer customer = Assert.IsType<PolyBlobPartitionCustomer>(await set.GetEntityAsync("PolyBlobPartitionCustomer", "c1", Ct));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(9.5, Assert.IsType<PolyBlobPartitionOrder>(await set.GetEntityAsync("PolyBlobPartitionOrder", "o1", Ct)).Total);
        Assert.Null(await set.GetEntityOrDefaultAsync("unused", "c1", Ct));

        PolyBlobPartitionOrder? found = await set.OfType<PolyBlobPartitionOrder>().FirstOrDefaultAsync(Ct);
        Assert.Equal("o1", found?.RowKey);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RowKeyDiscriminator_StoresTypeInRowKeyAndRoundTrips(bool useTags)
    {
        BlobSet<PolyBlobRowBase> set = ResolveDiscriminators(useTags).PolyRowBlobs;

        await set.AddEntityAsync(new PolyBlobRowCustomer { PartitionKey = PartitionA, RowKey = "unused", Name = "Alice" }, Ct);
        await set.AddEntityAsync(new PolyBlobRowOrder { PartitionKey = PartitionA, RowKey = "unused", Total = 9.5 }, Ct);

        PolyBlobRowCustomer customer = Assert.IsType<PolyBlobRowCustomer>(await set.GetEntityAsync(PartitionA, "PolyBlobRowCustomer", Ct));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(9.5, Assert.IsType<PolyBlobRowOrder>(await set.GetEntityAsync(PartitionA, "PolyBlobRowOrder", Ct)).Total);
        Assert.Null(await set.GetEntityOrDefaultAsync(PartitionA, "unused", Ct));

        List<PolyBlobRowCustomer> customers = await set.OfType<PolyBlobRowCustomer>().ToListAsync(Ct);
        Assert.Equal("Alice", Assert.Single(customers).Name);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DiscriminatorValue_IsStoredInTypeTagOrMetadata(bool useTags)
    {
        PolyBlobContext context = ResolveBlobs(useTags);
        await context.PolyBlobs.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100, "north"), Ct);

        BlobContainerClient container = new BlobServiceClient(ConnectionString).GetBlobContainerClient("polyblobs");
        BlobItem? item = null;
        await foreach (BlobItem candidate in container.GetBlobsAsync(BlobTraits.Metadata | BlobTraits.Tags, cancellationToken: Ct))
        {
            if (candidate.Name.EndsWith("c1", StringComparison.Ordinal))
            {
                item = candidate;
            }
        }

        Assert.NotNull(item);

        if (useTags)
        {
            Assert.Equal("PolyBlobCustomer", item.Tags["type"]);
        }
        else
        {
            Assert.Equal("PolyBlobCustomer", item.Metadata["type"]);
        }
    }

    [Fact]
    public async Task CustomSerializer_RoundTripsPolymorphicBlobs_WithDiscriminatorOutsideJson()
    {
        PolyBlobSerializer serializer = new();
        PolyBlobContext writer = ResolveBlobs(useTags: true, serializer);

        await writer.PolyBlobs.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100, "north"), Ct);
        await writer.PolyBlobs.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3, "north"), Ct);

        Assert.Equal(2, serializer.Payloads.Count);
        Assert.All(serializer.Payloads, payload => Assert.DoesNotContain("PolyBlob", payload, StringComparison.Ordinal));

        PolyBlobContext reader = ResolveBlobs(useTags: true, serializer);
        PolyBlobCustomer customer = Assert.IsType<PolyBlobCustomer>(await reader.PolyBlobs.GetEntityAsync(PartitionA, "c1", Ct));
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(100, customer.Credit);

        PolyBlobOrder order = Assert.IsType<PolyBlobOrder>(await reader.PolyBlobs.GetEntityAsync(PartitionA, "o1", Ct));
        Assert.Equal(42.5, order.Total);
        Assert.Equal(3, order.Items);

        Assert.Single(await reader.PolyBlobs.OfType<PolyBlobOrder>().ToListAsync(Ct));
    }

    [Fact]
    public async Task EfBlockTph_SaveChangesToListFindAndOfType_ReturnConcreteTypes()
    {
        await using (PolyBlobEfBlockContext writer = CreateEfBlockContext())
        {
            await writer.Database.EnsureCreatedAsync(Ct);
            await writer.PolyBlobs.AddRangeAsync(
                NewCustomer(PartitionA, "c1", "Alice", 100, "north"),
                NewOrder(PartitionA, "o1", 42.5, 3, "north"),
                NewCustomer(PartitionB, "c2", "Bob", 5, "south"),
                NewOrder(PartitionB, "o2", 7, 1, "south"));
            Assert.Equal(4, await writer.SaveChangesAsync(Ct));
        }

        await using PolyBlobEfBlockContext reader = CreateEfBlockContext();

        List<PolyBlobBase> all = await reader.PolyBlobs.ToListAsync(Ct);
        Assert.Equal(4, all.Count);
        Assert.Equal("Alice", Assert.IsType<PolyBlobCustomer>(all.Single(x => x.RowKey == "c1")).Name);
        Assert.Equal(42.5, Assert.IsType<PolyBlobOrder>(all.Single(x => x.RowKey == "o1")).Total);

        PolyBlobBase? found = await reader.PolyBlobs.FindAsync(Key(PartitionA, "o1"), Ct);
        Assert.IsType<PolyBlobOrder>(found);

        List<PolyBlobCustomer> north = await reader.PolyBlobs.OfType<PolyBlobCustomer>()
            .Where(c => c.Region == "north")
            .ToListAsync(Ct);
        Assert.Equal("c1", Assert.Single(north).RowKey);

        List<PolyBlobCustomer> hybrid = await reader.PolyBlobs.OfType<PolyBlobCustomer>()
            .Where(c => c.Region == "north" && c.Credit > 50)
            .ToListAsync(Ct);
        Assert.Equal("c1", Assert.Single(hybrid).RowKey);

        List<PolyBlobOrder> named = await reader.PolyBlobs.OfType<PolyBlobOrder>()
            .Where(o => o.Total > 5)
            .ToListAsync(Ct);
        Assert.Equal(2, named.Count);
    }

    [Fact]
    public async Task EfBlockTph_StaleUpdate_ThrowsDbUpdateConcurrencyException()
    {
        await using (PolyBlobEfBlockContext seed = CreateEfBlockContext())
        {
            await seed.Database.EnsureCreatedAsync(Ct);
            await seed.PolyBlobs.AddAsync(NewCustomer(PartitionA, "shared", "seed", 1, "north"), Ct);
            await seed.SaveChangesAsync(Ct);
        }

        await using PolyBlobEfBlockContext contextA = CreateEfBlockContext();
        await using PolyBlobEfBlockContext contextB = CreateEfBlockContext();

        PolyBlobCustomer customerA = Assert.IsType<PolyBlobCustomer>(await contextA.PolyBlobs.FindAsync(Key(PartitionA, "shared"), Ct));
        PolyBlobCustomer customerB = Assert.IsType<PolyBlobCustomer>(await contextB.PolyBlobs.FindAsync(Key(PartitionA, "shared"), Ct));

        customerA.Name = "from-a";
        await contextA.SaveChangesAsync(Ct);

        customerB.Name = "from-b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task EfAppendTph_SaveChangesQueryAndStaleUpdate_ReturnConcreteTypesAndDetectConflicts()
    {
        await using (PolyBlobEfAppendContext seed = CreateEfAppendContext())
        {
            await seed.Database.EnsureCreatedAsync(Ct);
            await seed.PolyEfAppends.AddRangeAsync(
                NewCustomer(PartitionA, "c1", "Alice", 100, "north"),
                NewOrder(PartitionA, "o1", 42.5, 3, "north"));
            Assert.Equal(2, await seed.SaveChangesAsync(Ct));
        }

        await using (PolyBlobEfAppendContext updater = CreateEfAppendContext())
        {
            PolyBlobOrder order = Assert.IsType<PolyBlobOrder>(await updater.PolyEfAppends.FindAsync(Key(PartitionA, "o1"), Ct));
            order.Total = 50;
            Assert.Equal(1, await updater.SaveChangesAsync(Ct));
        }

        await using PolyBlobEfAppendContext reader = CreateEfAppendContext();
        Assert.Equal(50.0, Assert.IsType<PolyBlobOrder>(await reader.PolyEfAppends.FindAsync(Key(PartitionA, "o1"), Ct)).Total);
        Assert.Equal("c1", Assert.Single(await reader.PolyEfAppends.OfType<PolyBlobCustomer>().Where(c => c.Name == "Alice").ToListAsync(Ct)).RowKey);

        await using PolyBlobEfAppendContext contextA = CreateEfAppendContext();
        await using PolyBlobEfAppendContext contextB = CreateEfAppendContext();

        PolyBlobOrder orderA = Assert.IsType<PolyBlobOrder>(await contextA.PolyEfAppends.FindAsync(Key(PartitionA, "o1"), Ct));
        PolyBlobOrder orderB = Assert.IsType<PolyBlobOrder>(await contextB.PolyEfAppends.FindAsync(Key(PartitionA, "o1"), Ct));

        orderA.Items = 10;
        await contextA.SaveChangesAsync(Ct);

        orderB.Items = 20;
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(Ct));
    }

    [Fact]
    public async Task TableContextWrite_IsReadAndUpdatedByEfCore_AndSeenByTableContextAfterwards()
    {
        PolyBlobContext context = ResolveBlobs(useTags: true);
        await context.PolyBlobs.AddEntityAsync(NewCustomer(PartitionA, "c1", "Alice", 100, "north"), Ct);
        await context.PolyBlobs.AddEntityAsync(NewOrder(PartitionA, "o1", 42.5, 3, "north"), Ct);

        await using (PolyBlobEfBlockContext ef = CreateEfBlockContext())
        {
            PolyBlobCustomer customer = Assert.IsType<PolyBlobCustomer>(await ef.PolyBlobs.FindAsync(Key(PartitionA, "c1"), Ct));
            Assert.Equal("Alice", customer.Name);
            Assert.Equal(100, customer.Credit);
            Assert.Equal("north", customer.Region);

            customer.Name = "Alicia";
            Assert.Equal(1, await ef.SaveChangesAsync(Ct));
        }

        PolyBlobCustomer viaTable = Assert.IsType<PolyBlobCustomer>(await context.PolyBlobs.GetEntityAsync(PartitionA, "c1", Ct));
        Assert.Equal("Alicia", viaTable.Name);
        Assert.Equal(42.5, Assert.IsType<PolyBlobOrder>(await context.PolyBlobs.GetEntityAsync(PartitionA, "o1", Ct)).Total);
    }

    [Fact]
    public async Task EfCoreWrite_IsReadAsConcreteTypesByTableContext()
    {
        await using (PolyBlobEfBlockContext ef = CreateEfBlockContext())
        {
            await ef.Database.EnsureCreatedAsync(Ct);
            await ef.PolyBlobs.AddAsync(NewCustomer(PartitionB, "c2", "Bob", 5, "south"), Ct);
            await ef.PolyBlobs.AddAsync(NewOrder(PartitionB, "o2", 7, 1, "south"), Ct);
            Assert.Equal(2, await ef.SaveChangesAsync(Ct));
        }

        PolyBlobContext context = ResolveBlobs(useTags: true);

        PolyBlobCustomer customer = Assert.IsType<PolyBlobCustomer>(await context.PolyBlobs.GetEntityOrDefaultAsync(PartitionB, "c2", Ct));
        Assert.Equal("Bob", customer.Name);
        Assert.Equal(5, customer.Credit);

        PolyBlobOrder order = Assert.IsType<PolyBlobOrder>(await context.PolyBlobs.GetEntityOrDefaultAsync(PartitionB, "o2", Ct));
        Assert.Equal(7.0, order.Total);
        Assert.Equal(1, order.Items);

        PolyBlobOrder southOrder = Assert.Single(await context.PolyBlobs.OfType<PolyBlobOrder>().Where(o => o.Region == "south").ToListAsync(Ct));
        Assert.Equal("o2", southOrder.RowKey);
    }

    [Fact]
    public async Task OfType_WithConflictingDiscriminatorKeyFilter_BatchDeleteDoesNotDeleteOtherDerivedType()
    {
        PolyBlobDiscriminatorContext context = ResolveDiscriminators(useTags: true);

        await context.PolyPartitionBlobs.AddEntityAsync(new PolyBlobPartitionCustomer { PartitionKey = "unused", RowKey = "c1", Name = "Alice" }, Ct);
        await context.PolyPartitionBlobs.AddEntityAsync(new PolyBlobPartitionOrder { PartitionKey = "unused", RowKey = "o1", Total = 42.5 }, Ct);

        int deleted = await context.PolyPartitionBlobs
            .OfType<PolyBlobPartitionCustomer>()
            .Where(c => c.PartitionKey == nameof(PolyBlobPartitionOrder))
            .BatchDeleteAsync(Ct);

        Assert.Equal(0, deleted);

        PolyBlobPartitionOrder? order = Assert.IsType<PolyBlobPartitionOrder>(
            await context.PolyPartitionBlobs.GetEntityOrDefaultAsync(nameof(PolyBlobPartitionOrder), "o1", Ct));
        Assert.Equal(42.5, order.Total);

        PolyBlobPartitionCustomer? customer = Assert.IsType<PolyBlobPartitionCustomer>(
            await context.PolyPartitionBlobs.GetEntityOrDefaultAsync(nameof(PolyBlobPartitionCustomer), "c1", Ct));
        Assert.Equal("Alice", customer.Name);
    }

    [Fact]
    public async Task DiscriminatorKeyModes_DeserializeHydratesKeyAndRuntimeFilterMatches()
    {
        PolyBlobDiscriminatorContext context = ResolveDiscriminators(useTags: true);

        await context.PolyPartitionBlobs.AddEntityAsync(new PolyBlobPartitionCustomer { PartitionKey = "unused", RowKey = "c1", Name = "Alice" }, Ct);
        await context.PolyPartitionBlobs.AddEntityAsync(new PolyBlobPartitionCustomer { PartitionKey = "unused", RowKey = "c2", Name = "Bob" }, Ct);
        await context.PolyPartitionBlobs.AddEntityAsync(new PolyBlobPartitionOrder { PartitionKey = "unused", RowKey = "o1", Total = 10.0 }, Ct);

        PolyBlobPartitionCustomer loadedCustomer = Assert.IsType<PolyBlobPartitionCustomer>(
            await context.PolyPartitionBlobs.GetEntityAsync(nameof(PolyBlobPartitionCustomer), "c1", Ct));
        Assert.Equal(nameof(PolyBlobPartitionCustomer), loadedCustomer.PartitionKey);

        List<PolyBlobPartitionCustomer> filteredCustomers = await context.PolyPartitionBlobs
            .OfType<PolyBlobPartitionCustomer>()
            .Where(c => c.PartitionKey == nameof(PolyBlobPartitionCustomer) && c.Name == "Alice")
            .ToListAsync(Ct);
        PolyBlobPartitionCustomer matchedCustomer = Assert.Single(filteredCustomers);
        Assert.Equal("c1", matchedCustomer.RowKey);
        Assert.Equal(nameof(PolyBlobPartitionCustomer), matchedCustomer.PartitionKey);

        await context.PolyRowBlobs.AddEntityAsync(new PolyBlobRowCustomer { PartitionKey = PartitionA, RowKey = "unused", Name = "Cara" }, Ct);
        await context.PolyRowBlobs.AddEntityAsync(new PolyBlobRowOrder { PartitionKey = PartitionA, RowKey = "unused", Total = 99.0 }, Ct);

        PolyBlobRowCustomer loadedRowCustomer = Assert.IsType<PolyBlobRowCustomer>(
            await context.PolyRowBlobs.GetEntityAsync(PartitionA, nameof(PolyBlobRowCustomer), Ct));
        Assert.Equal(nameof(PolyBlobRowCustomer), loadedRowCustomer.RowKey);

        List<PolyBlobRowCustomer> filteredRowCustomers = await context.PolyRowBlobs
            .OfType<PolyBlobRowCustomer>()
            .Where(c => c.RowKey == nameof(PolyBlobRowCustomer) && c.Name == "Cara")
            .ToListAsync(Ct);
        PolyBlobRowCustomer matchedRowCustomer = Assert.Single(filteredRowCustomers);
        Assert.Equal(PartitionA, matchedRowCustomer.PartitionKey);
        Assert.Equal(nameof(PolyBlobRowCustomer), matchedRowCustomer.RowKey);
    }
}
