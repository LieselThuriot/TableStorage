using System.ComponentModel.DataAnnotations.Schema;
using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Tests.Infrastructure;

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

[Collection("Azurite Collection")]
public sealed class TableStorageEfCoreIntegrationTests(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private readonly string _tableSuffix = Guid.NewGuid().ToString("N")[..16];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await using IntegrationDbContext context = CreateContext();
        await context.Database.EnsureDeletedAsync();
    }

    private IntegrationDbContext CreateContext(Action<TableOptions>? configureTables = null)
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(azuriteFixture.ConnectionString, configureTables)
            .ReplaceService<IModelCacheKeyFactory, IntegrationModelCacheKeyFactory>()
            .Options;

        return new IntegrationDbContext(options, _tableSuffix);
    }

    private async Task EnsureSchemaAsync()
    {
        await using IntegrationDbContext context = CreateContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedItemsAsync()
    {
        await EnsureSchemaAsync();

        await using IntegrationDbContext context = CreateContext();
        await context.Items.AddRangeAsync(
            new IntegrationItem { PartitionKey = "p1", RowKey = "r1", Name = "alpha", Quantity = 1, IsActive = true },
            new IntegrationItem { PartitionKey = "p1", RowKey = "r2", Name = "beta", Quantity = 5, IsActive = true },
            new IntegrationItem { PartitionKey = "p2", RowKey = "r1", Name = "gamma", Quantity = 10, IsActive = false },
            new IntegrationItem { PartitionKey = "p3", RowKey = "r1", Name = "delta", Quantity = 7, IsActive = true });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private TableClient RawItemsTable()
        => new(azuriteFixture.ConnectionString, $"ItgItems{_tableSuffix}");

    private static object?[] Key(string partitionKey, string rowKey) => [partitionKey, rowKey];

    private static T Runtime<T>(T value) => value;

    [Fact]
    public async Task EnsureCreatedAsync_ReturnsTrueFirstTimeAndFalseSecondTime()
    {
        await using IntegrationDbContext context = CreateContext();

        Assert.True(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.False(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task EnsureDeletedAsync_ReturnsTrueWhenDeletedAndFalseWhenAbsent()
    {
        await using IntegrationDbContext context = CreateContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        Assert.True(await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken));
        Assert.False(await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CanConnectAsync_ReturnsTrueAgainstAzurite()
    {
        await using IntegrationDbContext context = CreateContext();

        Assert.True(await context.Database.CanConnectAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void EnsureCreated_Sync_ReturnsTrueFirstTimeAndFalseSecondTime()
    {
        using IntegrationDbContext context = CreateContext();

        Assert.True(context.Database.EnsureCreated());
        Assert.False(context.Database.EnsureCreated());
        Assert.True(context.Database.CanConnect());
    }

    [Fact]
    public async Task AddAndSaveChangesAsync_PersistsEntity_FindAsyncReadsItBack()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await writer.Items.AddAsync(new IntegrationItem { PartitionKey = "crud", RowKey = "item-1", Name = "Widget", Quantity = 3, IsActive = true }, TestContext.Current.CancellationToken);
            Assert.Equal(1, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        IntegrationItem? found = await reader.Items.FindAsync(Key("crud", "item-1"), TestContext.Current.CancellationToken);

        Assert.NotNull(found);
        Assert.Equal("Widget", found.Name);
        Assert.Equal(3, found.Quantity);
        Assert.True(found.IsActive);
    }

    [Fact]
    public async Task ModifyTrackedEntity_SaveChangesAsync_PersistsChanges()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await writer.Items.AddAsync(new IntegrationItem { PartitionKey = "crud", RowKey = "item-2", Name = "before", Quantity = 1 }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (IntegrationDbContext updater = CreateContext())
        {
            IntegrationItem item = (await updater.Items.FindAsync(Key("crud", "item-2"), TestContext.Current.CancellationToken))!;
            item.Name = "after";
            item.Quantity = 2;
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        IntegrationItem updated = (await reader.Items.FindAsync(Key("crud", "item-2"), TestContext.Current.CancellationToken))!;
        Assert.Equal("after", updated.Name);
        Assert.Equal(2, updated.Quantity);
    }

    [Fact]
    public async Task RemoveAndSaveChangesAsync_DeletesEntity()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await writer.Items.AddAsync(new IntegrationItem { PartitionKey = "crud", RowKey = "item-3", Name = "doomed" }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (IntegrationDbContext remover = CreateContext())
        {
            IntegrationItem item = (await remover.Items.FindAsync(Key("crud", "item-3"), TestContext.Current.CancellationToken))!;
            remover.Items.Remove(item);
            Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        Assert.Null(await reader.Items.FindAsync(Key("crud", "item-3"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SyncCrud_SaveChanges_AndToList_RoundTrip()
    {
        using (IntegrationDbContext setup = CreateContext())
        {
            setup.Database.EnsureCreated();
        }

        using (IntegrationDbContext writer = CreateContext())
        {
            writer.Items.Add(new IntegrationItem { PartitionKey = "sync", RowKey = "a", Name = "one", Quantity = 1 });
            writer.Items.Add(new IntegrationItem { PartitionKey = "sync", RowKey = "b", Name = "two", Quantity = 2 });
            Assert.Equal(2, writer.SaveChanges());
        }

        using IntegrationDbContext reader = CreateContext();
        List<IntegrationItem> items = [.. reader.Items.Where(x => x.PartitionKey == "sync")];

        Assert.Equal(2, items.Count);
        Assert.Contains(items, x => x.RowKey == "a" && x.Name == "one");
        Assert.Contains(items, x => x.RowKey == "b" && x.Name == "two");
    }

    [Fact]
    public async Task AliasedKeys_FindAsync_Where_AndSaveChangesAsync_UseProxyKeys()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await writer.AliasedItems.AddAsync(new IntegrationAliasedItem { CustomPk = "tenant-1", CustomRk = "order-1", Description = "first" }, TestContext.Current.CancellationToken);
            Assert.Equal(1, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (IntegrationDbContext updater = CreateContext())
        {
            IntegrationAliasedItem found = (await updater.AliasedItems.FindAsync(Key("tenant-1", "order-1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("first", found.Description);

            found.Description = "updated";
            await updater.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using IntegrationDbContext reader = CreateContext();
        IntegrationAliasedItem queried = await reader.AliasedItems
            .Where(x => x.CustomPk == "tenant-1" && x.CustomRk == "order-1")
            .SingleAsync(TestContext.Current.CancellationToken);

        Assert.Equal("updated", queried.Description);
        Assert.Equal("tenant-1", queried.CustomPk);
        Assert.Equal("order-1", queried.CustomRk);
    }

    [Fact]
    public async Task SaveChangesAsync_BatchesMoreThan100EntitiesInOnePartition()
    {
        await EnsureSchemaAsync();
        const string partition = "bulk-single";

        await using (IntegrationDbContext writer = CreateContext())
        {
            for (int i = 0; i < 125; i++)
            {
                await writer.Items.AddAsync(new IntegrationItem { PartitionKey = partition, RowKey = $"row-{i:D3}", Quantity = i }, TestContext.Current.CancellationToken);
            }

            Assert.Equal(125, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        Assert.Equal(125, await reader.Items.CountAsync(x => x.PartitionKey == partition, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SaveChangesAsync_SingleCall_PersistsMultiplePartitionsAndTables()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await AddItemsAsync(writer, "p1", 60);
            await AddItemsAsync(writer, "p2", 70);
            await AddItemsAsync(writer, "p3", 10);

            for (int i = 0; i < 30; i++)
            {
                await writer.AliasedItems.AddAsync(new IntegrationAliasedItem { CustomPk = "tenant-batch", CustomRk = $"order-{i:D3}" }, TestContext.Current.CancellationToken);
            }

            for (int i = 0; i < 5; i++)
            {
                await writer.ConvertedItems.AddAsync(new IntegrationConvertedItem { PartitionKey = "conv-batch", RowKey = $"c-{i}", Price = i }, TestContext.Current.CancellationToken);
            }

            Assert.Equal(175, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        Assert.Equal(60, await reader.Items.CountAsync(x => x.PartitionKey == "p1", TestContext.Current.CancellationToken));
        Assert.Equal(70, await reader.Items.CountAsync(x => x.PartitionKey == "p2", TestContext.Current.CancellationToken));
        Assert.Equal(10, await reader.Items.CountAsync(x => x.PartitionKey == "p3", TestContext.Current.CancellationToken));
        Assert.Equal(140, await reader.Items.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(30, await reader.AliasedItems.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(5, await reader.ConvertedItems.CountAsync(TestContext.Current.CancellationToken));

        static async Task AddItemsAsync(IntegrationDbContext context, string partition, int count)
        {
            for (int i = 0; i < count; i++)
            {
                await context.Items.AddAsync(new IntegrationItem { PartitionKey = partition, RowKey = $"row-{i:D3}", Quantity = i }, TestContext.Current.CancellationToken);
            }
        }
    }

    [Fact]
    public Task ChangesOnlyMerge_ModifiedProperty_PreservesOutOfBandProperty()
        => AssertMergePreservesOutOfBandPropertyAsync(options => options.ChangesOnly = true);

    [Fact]
    public Task TableModeMerge_ModifiedProperty_PreservesOutOfBandProperty()
        => AssertMergePreservesOutOfBandPropertyAsync(options => options.TableMode = TableUpdateMode.Merge);

    private async Task AssertMergePreservesOutOfBandPropertyAsync(Action<TableOptions> configureTables)
    {
        await EnsureSchemaAsync();
        const string partition = "merge";
        const string rowKey = "item-1";

        await using (IntegrationDbContext seed = CreateContext())
        {
            await seed.Items.AddAsync(new IntegrationItem { PartitionKey = partition, RowKey = rowKey, Name = "original", Quantity = 1 }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (IntegrationDbContext context = CreateContext(configureTables))
        {
            IntegrationItem item = (await context.Items.FindAsync(Key(partition, rowKey), TestContext.Current.CancellationToken))!;

            // Out-of-band change to Quantity: the tracked copy still holds the old value and is not modified.
            await RawItemsTable().UpdateEntityAsync(
                new TableEntity(partition, rowKey) { ["Quantity"] = 99 },
                ETag.All,
                TableUpdateMode.Merge,
                TestContext.Current.CancellationToken);

            // The loaded ETag is now stale, so accept the current server version to exercise the partial merge.
            context.Entry(item).Property(x => x.ETag).OriginalValue = ETag.All;

            item.Name = "updated";
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Response<TableEntity> raw = await RawItemsTable().GetEntityAsync<TableEntity>(partition, rowKey, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("updated", raw.Value["Name"]);
        Assert.Equal(99, raw.Value["Quantity"]);
    }

    [Fact]
    public async Task ReplaceUpdate_OverwritesEntityOnServer_DroppingOutOfBandProperty()
    {
        await EnsureSchemaAsync();
        const string partition = "replace";
        const string rowKey = "item-1";

        await using (IntegrationDbContext seed = CreateContext())
        {
            await seed.Items.AddAsync(new IntegrationItem { PartitionKey = partition, RowKey = rowKey, Name = "before", Quantity = 1 }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await RawItemsTable().UpsertEntityAsync(
            new TableEntity(partition, rowKey) { ["ExtraNote"] = "out-of-band" },
            TableUpdateMode.Merge,
            TestContext.Current.CancellationToken);

        await using (IntegrationDbContext context = CreateContext())
        {
            IntegrationItem item = (await context.Items.FindAsync(Key(partition, rowKey), TestContext.Current.CancellationToken))!;
            item.Name = "after";
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        Response<TableEntity> raw = await RawItemsTable().GetEntityAsync<TableEntity>(partition, rowKey, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("after", raw.Value["Name"]);
        Assert.False(raw.Value.ContainsKey("ExtraNote"));
    }

    [Fact]
    public async Task ConcurrentUpdateFromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext seed = CreateContext())
        {
            await seed.Items.AddAsync(new IntegrationItem { PartitionKey = "etag", RowKey = "shared", Name = "seed" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using IntegrationDbContext contextA = CreateContext();
        await using IntegrationDbContext contextB = CreateContext();

        IntegrationItem itemA = (await contextA.Items.FindAsync(Key("etag", "shared"), TestContext.Current.CancellationToken))!;
        IntegrationItem itemB = (await contextB.Items.FindAsync(Key("etag", "shared"), TestContext.Current.CancellationToken))!;

        itemA.Name = "from-a";
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        itemB.Name = "from-b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ETag_IsRefreshedAfterAdd_SoSecondSaveSucceeds()
    {
        await EnsureSchemaAsync();

        await using IntegrationDbContext context = CreateContext();
        IntegrationItem item = new() { PartitionKey = "etag", RowKey = "added", Name = "v1" };
        await context.Items.AddAsync(item, TestContext.Current.CancellationToken);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.NotEqual(default, item.ETag);

        item.Name = "v2";
        Assert.Equal(1, await context.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using IntegrationDbContext reader = CreateContext();
        Assert.Equal("v2", (await reader.Items.FindAsync(Key("etag", "added"), TestContext.Current.CancellationToken))!.Name);
    }

    [Fact]
    public async Task ETag_IsRefreshedAfterUpdate_SoSecondSaveSucceeds()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext seed = CreateContext())
        {
            await seed.Items.AddAsync(new IntegrationItem { PartitionKey = "etag", RowKey = "updated", Name = "v1" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using IntegrationDbContext context = CreateContext();
        IntegrationItem item = (await context.Items.FindAsync(Key("etag", "updated"), TestContext.Current.CancellationToken))!;
        ETag originalEtag = item.ETag;

        item.Name = "v2";
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(originalEtag, item.ETag);

        item.Name = "v3";
        Assert.Equal(1, await context.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using IntegrationDbContext reader = CreateContext();
        Assert.Equal("v3", (await reader.Items.FindAsync(Key("etag", "updated"), TestContext.Current.CancellationToken))!.Name);
    }

    [Fact]
    public async Task Where_WithConstantsAndCapturedVariables_FiltersCorrectly()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        Assert.Single(await reader.Items.Where(x => x.Name == "alpha").ToListAsync(TestContext.Current.CancellationToken));

        string target = Runtime("beta");
        Assert.Equal("beta", (await reader.Items.Where(x => x.Name == target).SingleAsync(TestContext.Current.CancellationToken)).Name);

        int minimum = Runtime(5);
        Assert.Equal(3, await reader.Items.Where(x => x.Quantity >= minimum).CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Where_ChainedWhereClauses_AreCombined()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        List<IntegrationItem> items = await reader.Items
            .Where(x => x.Quantity >= 5)
            .Where(x => x.IsActive)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["beta", "delta"], items.Select(x => x.Name).OrderBy(n => n, StringComparer.Ordinal));
    }

    [Fact]
    public async Task Where_PartitionKeyOrSplit_ReturnsRowsFromBothPartitions()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        List<IntegrationItem> items = await reader.Items
            .Where(x => x.PartitionKey == "p1" || x.PartitionKey == "p2")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, items.Count);
        Assert.DoesNotContain(items, x => x.PartitionKey == "p3");
    }

    [Fact]
    public async Task Select_AnonymousTypeDtoAndScalar_ProjectCorrectly()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        var anonymous = await reader.Items.Select(x => new { x.RowKey, x.Name }).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, anonymous.Count);
        Assert.Contains(anonymous, x => x.RowKey == "r2" && x.Name == "beta");

        List<IntegrationItemSummary> dtos = await reader.Items
            .Where(x => x.PartitionKey == "p1")
            .Select(x => new IntegrationItemSummary(x.RowKey, x.Name))
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, dtos.Count);
        Assert.Contains(dtos, x => x.RowKey == "r1" && x.Name == "alpha");

        List<string?> names = await reader.Items.Select(x => x.Name).ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(4, names.Count);
        Assert.Contains("gamma", names);
    }

    [Fact]
    public async Task Take_WithConstantAndParameter_LimitsResults()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        Assert.Equal(2, (await reader.Items.Take(2).ToListAsync(TestContext.Current.CancellationToken)).Count);

        int count = Runtime(3);
        Assert.Equal(3, (await reader.Items.Take(count).ToListAsync(TestContext.Current.CancellationToken)).Count);
    }

    [Fact]
    public async Task FirstSingleAndOrDefaultOperators_ReturnExpectedResults()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        Assert.NotNull(await reader.Items.FirstAsync(TestContext.Current.CancellationToken));
        Assert.Equal("alpha", (await reader.Items.FirstAsync(x => x.Name == "alpha", TestContext.Current.CancellationToken)).Name);
        Assert.Null(await reader.Items.FirstOrDefaultAsync(x => x.Name == "missing", TestContext.Current.CancellationToken));
        Assert.Equal("beta", (await reader.Items.SingleAsync(x => x.Name == "beta", TestContext.Current.CancellationToken)).Name);
        Assert.Null(await reader.Items.SingleOrDefaultAsync(x => x.Name == "missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SingleAsync_WhenMultipleRowsMatch_ThrowsInvalidOperationException()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.Items.SingleAsync(x => x.RowKey == "r1", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AnyAsync_WithAndWithoutPredicate_ReturnsExpectedResults()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        Assert.True(await reader.Items.AnyAsync(TestContext.Current.CancellationToken));
        Assert.True(await reader.Items.AnyAsync(x => x.Name == "gamma", TestContext.Current.CancellationToken));
        Assert.False(await reader.Items.AnyAsync(x => x.Name == "missing", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CountAndLongCount_WithAndWithoutPredicate_ReturnExpectedValues()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        Assert.Equal(4, await reader.Items.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, await reader.Items.CountAsync(x => x.IsActive == true, TestContext.Current.CancellationToken));
        Assert.Equal(4L, await reader.Items.LongCountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2L, await reader.Items.LongCountAsync(x => x.Quantity > 5, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AsNoTracking_DoesNotTrackEntity_AndChangesAreNotSaved()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        IntegrationItem untracked = await reader.Items.AsNoTracking().FirstAsync(x => x.Name == "alpha", TestContext.Current.CancellationToken);
        Assert.Empty(reader.ChangeTracker.Entries());

        untracked.Name = "changed-without-tracking";
        Assert.Equal(0, await reader.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using IntegrationDbContext verifier = CreateContext();
        Assert.Equal("alpha", (await verifier.Items.FirstAsync(x => x.Name == "alpha", TestContext.Current.CancellationToken)).Name);
    }

    [Fact]
    public async Task DefaultTracking_TracksEntity_AndResolvesIdentityOnRepeatQuery()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        IntegrationItem first = await reader.Items.FirstAsync(x => x.Name == "alpha", TestContext.Current.CancellationToken);
        Assert.Contains(reader.ChangeTracker.Entries<IntegrationItem>(), e => ReferenceEquals(e.Entity, first));

        IntegrationItem second = await reader.Items.FirstAsync(x => x.Name == "alpha", TestContext.Current.CancellationToken);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task UnsupportedServerSideOperators_ThrowWithAsEnumerableGuidance()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        InvalidOperationException orderByException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.Items.OrderBy(x => x.Name).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Contains(".AsEnumerable()", orderByException.Message, StringComparison.Ordinal);

        InvalidOperationException skipException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.Items.Skip(1).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Contains(".AsEnumerable()", skipException.Message, StringComparison.Ordinal);

        InvalidOperationException groupByException = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.Items.GroupBy(x => x.Name).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Contains(".AsEnumerable()", groupByException.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ValueConverters_EnumAsString_AndDecimalAsDouble_RoundTrip()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            await writer.ConvertedItems.AddAsync(new IntegrationConvertedItem { PartitionKey = "conv", RowKey = "c1", Status = IntegrationStatus.Published, Price = 12.5m }, TestContext.Current.CancellationToken);
            await writer.ConvertedItems.AddAsync(new IntegrationConvertedItem { PartitionKey = "conv", RowKey = "c2", Status = IntegrationStatus.Archived, Price = 3.25m }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using IntegrationDbContext reader = CreateContext();

        IntegrationConvertedItem found = (await reader.ConvertedItems.FindAsync(Key("conv", "c1"), TestContext.Current.CancellationToken))!;
        Assert.Equal(IntegrationStatus.Published, found.Status);
        Assert.Equal(12.5m, found.Price);

        List<IntegrationConvertedItem> published = await reader.ConvertedItems
            .Where(x => x.Status == IntegrationStatus.Published)
            .ToListAsync(TestContext.Current.CancellationToken);
        IntegrationConvertedItem single = Assert.Single(published);
        Assert.Equal("c1", single.RowKey);

        List<IntegrationConvertedItem> expensive = await reader.ConvertedItems
            .Where(x => x.Price > 10m)
            .ToListAsync(TestContext.Current.CancellationToken);
        IntegrationConvertedItem expensiveItem = Assert.Single(expensive);
        Assert.Equal("c1", expensiveItem.RowKey);
    }

    [Fact]
    public async Task DependencyInjection_ParameterlessUseTableStorage_ResolvesRegisteredTableServiceClient()
    {
        ServiceCollection services = new();
        services.AddSingleton(new TableServiceClient(azuriteFixture.ConnectionString));
        services.AddDbContext<IntegrationDiDbContext>(options => options.UseTableStorage());

        await using ServiceProvider serviceProvider = services.BuildServiceProvider();

        try
        {
            await using (AsyncServiceScope scope = serviceProvider.CreateAsyncScope())
            {
                IntegrationDiDbContext context = scope.ServiceProvider.GetRequiredService<IntegrationDiDbContext>();
                Assert.True(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));

                await context.Items.AddAsync(new IntegrationItem { PartitionKey = "di", RowKey = "d1", Name = "from-di", Quantity = 4 }, TestContext.Current.CancellationToken);
                Assert.Equal(1, await context.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using AsyncServiceScope verifyScope = serviceProvider.CreateAsyncScope();
            IntegrationDiDbContext verifier = verifyScope.ServiceProvider.GetRequiredService<IntegrationDiDbContext>();
            IntegrationItem found = (await verifier.Items.FindAsync(Key("di", "d1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("from-di", found.Name);
            Assert.Equal(4, found.Quantity);
        }
        finally
        {
            await using AsyncServiceScope cleanupScope = serviceProvider.CreateAsyncScope();
            await cleanupScope.ServiceProvider.GetRequiredService<IntegrationDiDbContext>().Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task WhereAfterTake_ThrowsInvalidOperationExceptionWithAsEnumerableGuidance()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => reader.Items.Take(2).Where(x => x.IsActive).ToListAsync(TestContext.Current.CancellationToken));

        Assert.Contains(".AsEnumerable()", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Select_UnmappedComputedProperty_FetchesRequiredColumnsAndReturnsComputedValue()
    {
        await SeedItemsAsync();
        await using IntegrationDbContext reader = CreateContext();

        List<string> labels = await reader.Items
            .Where(x => x.PartitionKey == "p1")
            .Select(x => x.ComputedLabel)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["alpha:1", "beta:5"], labels.OrderBy(l => l, StringComparer.Ordinal));

        var projected = await reader.Items
            .Where(x => x.PartitionKey == "p1")
            .Select(x => new { x.RowKey, x.ComputedLabel })
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(
            [("r1", "alpha:1"), ("r2", "beta:5")],
            projected.OrderBy(p => p.RowKey, StringComparer.Ordinal).Select(p => (p.RowKey, p.ComputedLabel)));
    }

    [Fact]
    public async Task SaveChangesAsync_MissingTable_ThrowsDbUpdateExceptionNotConcurrencyException()
    {
        // Do NOT call EnsureSchemaAsync so the table does not exist.
        await using IntegrationDbContext context = CreateContext(options => options.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled);

        IntegrationItem entity = new() { PartitionKey = "missing", RowKey = "r1", Name = "updated", ETag = ETag.All };
        context.Items.Attach(entity);
        context.Entry(entity).State = EntityState.Modified;

        DbUpdateException exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.IsNotType<DbUpdateConcurrencyException>(exception);
    }

    [Fact]
    public async Task ConcurrentDeleteFromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext seed = CreateContext())
        {
            await seed.Items.AddAsync(new IntegrationItem { PartitionKey = "del-etag", RowKey = "shared", Name = "seed" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using IntegrationDbContext contextA = CreateContext();
        await using IntegrationDbContext contextB = CreateContext();

        IntegrationItem itemA = (await contextA.Items.FindAsync(Key("del-etag", "shared"), TestContext.Current.CancellationToken))!;
        IntegrationItem itemB = (await contextB.Items.FindAsync(Key("del-etag", "shared"), TestContext.Current.CancellationToken))!;

        contextA.Items.Remove(itemA);
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        contextB.Items.Remove(itemB);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task TrackChangesEntity_EndToEndCrud_WorksAndResetsDirtyState()
    {
        await EnsureSchemaAsync();

        await using (IntegrationDbContext writer = CreateContext())
        {
            IntegrationTrackedItem entity = new() { PartitionKey = "tc", RowKey = "t1", Title = "initial", Views = 1 };
            await writer.TrackedItems.AddAsync(entity, TestContext.Current.CancellationToken);
            Assert.Equal(1, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
            Assert.False(entity.IsChanged());
        }

        await using (IntegrationDbContext updater = CreateContext())
        {
            IntegrationTrackedItem found = (await updater.TrackedItems.FindAsync(Key("tc", "t1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("initial", found.Title);
            Assert.Equal(1, found.Views);
            Assert.False(found.IsChanged());

            found.Title = "updated";
            found.Views = 42;
            Assert.True(found.IsChanged());
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
            Assert.False(found.IsChanged());
        }

        await using (IntegrationDbContext deleter = CreateContext())
        {
            IntegrationTrackedItem found = (await deleter.TrackedItems.FindAsync(Key("tc", "t1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("updated", found.Title);
            Assert.Equal(42, found.Views);

            deleter.TrackedItems.Remove(found);
            Assert.Equal(1, await deleter.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using IntegrationDbContext reader = CreateContext();
        Assert.Null(await reader.TrackedItems.FindAsync(Key("tc", "t1"), TestContext.Current.CancellationToken));
    }
}
