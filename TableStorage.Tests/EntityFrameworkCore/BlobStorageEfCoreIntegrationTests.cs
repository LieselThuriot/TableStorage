using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

[TableSet(SupportBlobs = true, DisableTables = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobReceipt
{
    [Tag]
    public string? Region { get; set; }
    public string? Description { get; set; }
    public int Amount { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobInvoice
{
    [Tag]
    public string? Region { get; set; }
    public string? Owner { get; set; }
    public string? Description { get; set; }
    public int Amount { get; set; }
    public bool IsPaid { get; set; }
}

[TableSet(PartitionKey = nameof(CustomPk), RowKey = nameof(CustomRk), SupportBlobs = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobAliasedInvoice
{
    public string? Description { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class BlobAuditEntry
{
    [Tag]
    public string? Level { get; set; }
    public string? Message { get; set; }
}

[TableSet]
public partial class BlobMixedRecord
{
    public string? Name { get; set; }
    public int Quantity { get; set; }
}

[TableSet]
public partial class BlobPlainEntity
{
    public string? Name { get; set; }
}

public interface IBlobSuffixedContext
{
    public string Suffix { get; }
}

public sealed class BlobIntegrationDbContext(DbContextOptions options, string suffix) : DbContext(options), IBlobSuffixedContext
{
    public string Suffix { get; } = suffix;

    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    public DbSet<BlobAliasedInvoice> AliasedInvoices => Set<BlobAliasedInvoice>();

    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
        modelBuilder.Entity<BlobAliasedInvoice>().ToBlobContainer(AliasedContainerName);
        modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
    }

    public string InvoicesContainerName => $"bsiinvoices{Suffix}";

    public string AliasedContainerName => $"bsialiased{Suffix}";

    public string AuditsContainerName => $"bsiaudits{Suffix}";
}

public sealed class BlobMixedIntegrationDbContext(DbContextOptions options, string suffix) : DbContext(options), IBlobSuffixedContext
{
    public string Suffix { get; } = suffix;

    public DbSet<BlobMixedRecord> Records => Set<BlobMixedRecord>();

    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobMixedRecord>().ToTableStorage(RecordsTableName);
        modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
        modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
    }

    public string RecordsTableName => $"BsiRecords{Suffix}";

    public string InvoicesContainerName => $"bsimixinvoices{Suffix}";

    public string AuditsContainerName => $"bsimixaudits{Suffix}";
}

public sealed class BlobDiDbContext(DbContextOptions<BlobDiDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobInvoice>().ToBlobContainer(ContainerName);

    public static string ContainerName { get; } = $"bsidi{Guid.NewGuid():N}"[..24];
}

public sealed class BlobTagModelDbContext(DbContextOptions<BlobTagModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobInvoice>(entity =>
        {
            entity.ToBlobContainer("bsitagmodel");
            entity.Property(x => x.Owner).IsBlobTag();
        });
}

public sealed class BlobAutoKindModelDbContext(DbContextOptions<BlobAutoKindModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobReceipt> Receipts => Set<BlobReceipt>();
}

public sealed class BlobZeroConfigDbContext(DbContextOptions<BlobZeroConfigDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> BsiZeroConfigInvoices => Set<BlobInvoice>();
}

public sealed class BlobAttributedMixedDbContext(DbContextOptions<BlobAttributedMixedDbContext> options) : DbContext(options)
{
    [TableStorage("BsiAttrMixedRecords")]
    public DbSet<BlobMixedRecord> Records => Set<BlobMixedRecord>();

    [BlobContainer("bsiattrmixedinvoices")]
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    [AppendBlobContainer("bsiattrmixedaudits")]
    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();
}

public sealed class BlobInvalidModelDbContext(DbContextOptions<BlobInvalidModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobPlainEntity> Plain => Set<BlobPlainEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobPlainEntity>().ToBlobContainer("bsiinvalid");
}

public sealed class BlobIntegrationModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime)
        => (base.Create(context, designTime), (context as IBlobSuffixedContext)?.Suffix ?? string.Empty);
}

public sealed class RecordingBlobSerializer : IBlobSerializer
{
    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    public List<string> Tables { get; } = [];

    public BinaryData Serialize<T>(string table, T entity) where T : IBlobEntity
    {
        Tables.Add(table);
        return BinaryData.FromObjectAsJson(entity, s_options);
    }

    public ValueTask<T?> DeserializeAsync<T>(string table, Stream entity, CancellationToken cancellationToken) where T : IBlobEntity
    {
        Tables.Add(table);
        return JsonSerializer.DeserializeAsync<T>(entity, s_options, cancellationToken);
    }
}

[Collection("Azurite Collection")]
public sealed class BlobStorageEfCoreIntegrationTests(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..16];

    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public async ValueTask DisposeAsync()
    {
        await using (BlobIntegrationDbContext blobs = CreateBlobContext())
        {
            await blobs.Database.EnsureDeletedAsync();
        }

        await using BlobMixedIntegrationDbContext mixed = CreateMixedContext();
        await mixed.Database.EnsureDeletedAsync();
    }

    private BlobIntegrationDbContext CreateBlobContext(Action<BlobOptions>? configureBlobs = null)
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseBlobStorage(azuriteFixture.ConnectionString, configureBlobs)
            .ReplaceService<IModelCacheKeyFactory, BlobIntegrationModelCacheKeyFactory>()
            .Options;

        return new BlobIntegrationDbContext(options, _suffix);
    }

    private BlobMixedIntegrationDbContext CreateMixedContext()
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(azuriteFixture.ConnectionString)
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, BlobIntegrationModelCacheKeyFactory>()
            .Options;

        return new BlobMixedIntegrationDbContext(options, _suffix);
    }

    private async Task EnsureBlobSchemaAsync()
    {
        await using BlobIntegrationDbContext context = CreateBlobContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
    }

    private async Task SeedInvoicesAsync()
    {
        await EnsureBlobSchemaAsync();

        await using BlobIntegrationDbContext context = CreateBlobContext();
        await context.Invoices.AddRangeAsync(
            new BlobInvoice { PartitionKey = "acme", RowKey = "inv-1", Category = "invoices", Region = "north", Owner = "ann", Description = "widgets", Amount = 100 },
            new BlobInvoice { PartitionKey = "acme", RowKey = "inv-2", Category = "invoices", Region = "south", Owner = "bob", Description = "gears", Amount = 250 },
            new BlobInvoice { PartitionKey = "globex", RowKey = "inv-1", Category = "refunds", Region = "north", Owner = "ann", Description = "returned", Amount = 40 },
            new BlobInvoice { PartitionKey = "initech", RowKey = "inv-1", Category = "invoices", Region = "west", Owner = "cy", Description = "widgets", Amount = 5 });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static object?[] Key(string partitionKey, string rowKey) => [partitionKey, rowKey];

    private async Task<bool> ContainerExistsAsync(string containerName)
    {
        BlobServiceClient client = new(azuriteFixture.ConnectionString);
        Response<bool> response = await client.GetBlobContainerClient(containerName).ExistsAsync(TestContext.Current.CancellationToken);
        return response.Value;
    }

    private bool TableExists(string tableName)
        => new TableServiceClient(azuriteFixture.ConnectionString).Query(filter: $"TableName eq '{tableName}'").Any();

    [Fact]
    public void BlobTagProperties_AreDiscoveredFromAttributesAndFluentConfiguration()
    {
        DbContextOptions<BlobTagModelDbContext> options = new DbContextOptionsBuilder<BlobTagModelDbContext>()
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .Options;

        using BlobTagModelDbContext context = new(options);
        IReadOnlyEntityType entityType = context.Model.FindEntityType(typeof(BlobInvoice))!;
        IReadOnlyCollection<string> tags = entityType.GetBlobTagPropertyNames();

        Assert.Contains("Category", tags);
        Assert.Contains("Region", tags);
        Assert.Contains("Owner", tags);
        Assert.DoesNotContain("Description", tags);
        Assert.DoesNotContain("Amount", tags);
    }

    [Fact]
    public void EntityWithoutSupportBlobs_MappedToBlobContainer_FailsModelValidation()
    {
        DbContextOptions<BlobInvalidModelDbContext> options = new DbContextOptionsBuilder<BlobInvalidModelDbContext>()
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .Options;

        using BlobInvalidModelDbContext context = new(options);

        Assert.Throws<InvalidOperationException>(() => context.Model);
    }

    [Fact]
    public void EntityWithSupportBlobsAndDisableTables_DefaultsToBlobStorageKind()
    {
        DbContextOptions<BlobAutoKindModelDbContext> options = new DbContextOptionsBuilder<BlobAutoKindModelDbContext>()
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .Options;

        using BlobAutoKindModelDbContext context = new(options);
        IReadOnlyEntityType entityType = context.Model.FindEntityType(typeof(BlobReceipt))!;

        Assert.Equal(TableStorageAnnotationNames.BlobKind, entityType.GetStorageKind());
    }

    [Fact]
    public async Task BlobOnlyContext_WithoutUseTableStorage_CanConnectAsync()
    {
        await using BlobIntegrationDbContext context = CreateBlobContext();

        Assert.True(await context.Database.CanConnectAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BlobOnlyContext_EnsureCreatedAsync_ReturnsTrueFirstTimeAndFalseSecondTime()
    {
        await using BlobIntegrationDbContext context = CreateBlobContext();

        Assert.True(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.False(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
        Assert.True(await ContainerExistsAsync(context.InvoicesContainerName));
    }

    [Fact]
    public async Task BlobOnlyContext_EnsureDeletedAsync_ReturnsTrueWhenDeletedAndFalseWhenAbsent()
    {
        await using BlobIntegrationDbContext context = CreateBlobContext();
        await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);

        Assert.True(await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken));
        Assert.False(await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken));
        Assert.False(await ContainerExistsAsync(context.InvoicesContainerName));
    }

    [Fact]
    public void BlobOnlyContext_SyncSchemaAndConnectionChecks_Work()
    {
        using BlobIntegrationDbContext context = CreateBlobContext();

        Assert.True(context.Database.CanConnect());
        Assert.True(context.Database.EnsureCreated());
        Assert.False(context.Database.EnsureCreated());
    }

    [Fact]
    public async Task BlockBlobs_AddAndSaveChangesAsync_FindAsyncReadsItBack()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            await writer.Invoices.AddAsync(new BlobInvoice { PartitionKey = "crud", RowKey = "inv-1", Category = "invoices", Region = "north", Description = "Widget", Amount = 3, IsPaid = true }, TestContext.Current.CancellationToken);
            Assert.Equal(1, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        BlobInvoice? found = await reader.Invoices.FindAsync(Key("crud", "inv-1"), TestContext.Current.CancellationToken);

        Assert.NotNull(found);
        Assert.Equal("Widget", found.Description);
        Assert.Equal(3, found.Amount);
        Assert.Equal("invoices", found.Category);
        Assert.Equal("north", found.Region);
        Assert.True(found.IsPaid);
    }

    [Fact]
    public async Task BlockBlobs_ModifyTrackedEntity_SaveChangesAsync_PersistsChanges()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            await writer.Invoices.AddAsync(new BlobInvoice { PartitionKey = "crud", RowKey = "inv-2", Category = "draft", Description = "before", Amount = 1 }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (BlobIntegrationDbContext updater = CreateBlobContext())
        {
            BlobInvoice invoice = (await updater.Invoices.FindAsync(Key("crud", "inv-2"), TestContext.Current.CancellationToken))!;
            invoice.Description = "after";
            invoice.Category = "invoices";
            invoice.Amount = 2;
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        BlobInvoice updated = (await reader.Invoices.FindAsync(Key("crud", "inv-2"), TestContext.Current.CancellationToken))!;
        Assert.Equal("after", updated.Description);
        Assert.Equal("invoices", updated.Category);
        Assert.Equal(2, updated.Amount);
    }

    [Fact]
    public async Task BlockBlobs_RemoveAndSaveChangesAsync_DeletesEntity()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            await writer.Invoices.AddAsync(new BlobInvoice { PartitionKey = "crud", RowKey = "inv-3", Description = "doomed" }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using (BlobIntegrationDbContext remover = CreateBlobContext())
        {
            BlobInvoice invoice = (await remover.Invoices.FindAsync(Key("crud", "inv-3"), TestContext.Current.CancellationToken))!;
            remover.Invoices.Remove(invoice);
            Assert.Equal(1, await remover.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        Assert.Null(await reader.Invoices.FindAsync(Key("crud", "inv-3"), TestContext.Current.CancellationToken));
    }

    [Fact]
    public void BlockBlobs_SyncSaveChanges_AndToList_RoundTrip()
    {
        using (BlobIntegrationDbContext setup = CreateBlobContext())
        {
            setup.Database.EnsureCreated();
        }

        using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            writer.Invoices.Add(new BlobInvoice { PartitionKey = "sync", RowKey = "a", Description = "one", Amount = 1 });
            writer.Invoices.Add(new BlobInvoice { PartitionKey = "sync", RowKey = "b", Description = "two", Amount = 2 });
            Assert.Equal(2, writer.SaveChanges());
        }

        using BlobIntegrationDbContext reader = CreateBlobContext();
        List<BlobInvoice> invoices = [.. reader.Invoices.Where(x => x.PartitionKey == "sync")];

        Assert.Equal(2, invoices.Count);
        Assert.Contains(invoices, x => x.RowKey == "a" && x.Description == "one");
        Assert.Contains(invoices, x => x.RowKey == "b" && x.Description == "two");
    }

    [Fact]
    public async Task AppendBlobs_AddFindUpdateDeleteAndQuery_RoundTrip()
    {
        await using (BlobIntegrationDbContext setup = CreateBlobContext())
        {
            await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        await using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            await writer.Audits.AddAsync(new BlobAuditEntry { PartitionKey = "log", RowKey = "a-1", Level = "info", Message = "started" }, TestContext.Current.CancellationToken);
            await writer.Audits.AddAsync(new BlobAuditEntry { PartitionKey = "log", RowKey = "a-2", Level = "warn", Message = "slow" }, TestContext.Current.CancellationToken);
            Assert.Equal(2, await writer.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (BlobIntegrationDbContext updater = CreateBlobContext())
        {
            BlobAuditEntry entry = (await updater.Audits.FindAsync(Key("log", "a-1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("started", entry.Message);

            entry.Message = "started-updated";
            Assert.Equal(1, await updater.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using (BlobIntegrationDbContext deleter = CreateBlobContext())
        {
            BlobAuditEntry entry = (await deleter.Audits.FindAsync(Key("log", "a-2"), TestContext.Current.CancellationToken))!;
            deleter.Audits.Remove(entry);
            Assert.Equal(1, await deleter.SaveChangesAsync(TestContext.Current.CancellationToken));
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        BlobAuditEntry remaining = (await reader.Audits.FindAsync(Key("log", "a-1"), TestContext.Current.CancellationToken))!;
        Assert.Equal("started-updated", remaining.Message);
        Assert.Null(await reader.Audits.FindAsync(Key("log", "a-2"), TestContext.Current.CancellationToken));

        BlobAuditEntry queried = await reader.Audits.Where(x => x.Level == "info").SingleAsync(TestContext.Current.CancellationToken);
        Assert.Equal("a-1", queried.RowKey);
    }

    [Fact]
    public async Task Queries_ServerSideTagFilter_ReturnsMatchingBlobs()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        List<BlobInvoice> invoices = await reader.Invoices
            .Where(x => x.Category == "invoices")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(3, invoices.Count);
        Assert.All(invoices, x => Assert.Equal("invoices", x.Category));
    }

    [Fact]
    public async Task Queries_HybridTagAndNonTagFilter_ReturnsMatchingBlobs()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        List<BlobInvoice> invoices = await reader.Invoices
            .Where(x => x.Category == "invoices" && x.Amount > 50)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, invoices.Count);
        Assert.Contains(invoices, x => x.RowKey == "inv-1" && x.PartitionKey == "acme");
        Assert.Contains(invoices, x => x.RowKey == "inv-2" && x.PartitionKey == "acme");
    }

    [Fact]
    public async Task Queries_PureNonTagFilter_ReturnsMatchingBlobs()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        List<BlobInvoice> invoices = await reader.Invoices
            .Where(x => x.Description == "widgets")
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(2, invoices.Count);
        Assert.All(invoices, x => Assert.Equal("widgets", x.Description));
    }

    [Fact]
    public async Task Queries_PartitionKeyFilter_ReturnsRowsFromPartition()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        Assert.Equal(2, await reader.Invoices.CountAsync(x => x.PartitionKey == "acme", TestContext.Current.CancellationToken));
        Assert.Equal(1, await reader.Invoices.CountAsync(x => x.PartitionKey == "globex", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Queries_AliasedPartitionKeyFilter_ReturnsRowsFromAliasedKeys()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext writer = CreateBlobContext())
        {
            await writer.AliasedInvoices.AddRangeAsync(
                new BlobAliasedInvoice { CustomPk = "tenant-1", CustomRk = "order-1", Category = "orders", Description = "first" },
                new BlobAliasedInvoice { CustomPk = "tenant-1", CustomRk = "order-2", Category = "orders", Description = "second" },
                new BlobAliasedInvoice { CustomPk = "tenant-2", CustomRk = "order-1", Category = "orders", Description = "other" });
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        BlobAliasedInvoice found = (await reader.AliasedInvoices.FindAsync(Key("tenant-1", "order-1"), TestContext.Current.CancellationToken))!;
        Assert.Equal("first", found.Description);

        List<BlobAliasedInvoice> tenantOne = await reader.AliasedInvoices
            .Where(x => x.CustomPk == "tenant-1")
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, tenantOne.Count);
        Assert.All(tenantOne, x => Assert.Equal("tenant-1", x.CustomPk));
    }

    [Fact]
    public async Task Queries_ProjectionsTakeAndSingleOperators_ReturnExpectedResults()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        var projected = await reader.Invoices
            .Where(x => x.PartitionKey == "acme")
            .Select(x => new { x.RowKey, x.Description })
            .ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, projected.Count);
        Assert.Contains(projected, x => x.RowKey == "inv-2" && x.Description == "gears");

        Assert.Equal(2, (await reader.Invoices.Take(2).ToListAsync(TestContext.Current.CancellationToken)).Count);

        Assert.NotNull(await reader.Invoices.FirstAsync(TestContext.Current.CancellationToken));
        Assert.Equal("gears", (await reader.Invoices.FirstAsync(x => x.Description == "gears", TestContext.Current.CancellationToken)).Description);
        Assert.Null(await reader.Invoices.FirstOrDefaultAsync(x => x.Description == "missing", TestContext.Current.CancellationToken));

        Assert.Equal("returned", (await reader.Invoices.SingleAsync(x => x.Description == "returned", TestContext.Current.CancellationToken)).Description);
        Assert.Null(await reader.Invoices.SingleOrDefaultAsync(x => x.Description == "missing", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InvalidOperationException>(() => reader.Invoices.SingleAsync(x => x.Description == "widgets", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Queries_AnyCountAndLongCount_ReturnExpectedValues()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        Assert.True(await reader.Invoices.AnyAsync(TestContext.Current.CancellationToken));
        Assert.True(await reader.Invoices.AnyAsync(x => x.Category == "refunds", TestContext.Current.CancellationToken));
        Assert.False(await reader.Invoices.AnyAsync(x => x.Category == "missing", TestContext.Current.CancellationToken));

        Assert.Equal(4, await reader.Invoices.CountAsync(TestContext.Current.CancellationToken));
        Assert.Equal(3, await reader.Invoices.CountAsync(x => x.Category == "invoices", TestContext.Current.CancellationToken));
        Assert.Equal(4L, await reader.Invoices.LongCountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Queries_AsNoTracking_DoesNotTrackEntity_AndChangesAreNotSaved()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        BlobInvoice untracked = await reader.Invoices.AsNoTracking().FirstAsync(x => x.Description == "gears", TestContext.Current.CancellationToken);
        Assert.Empty(reader.ChangeTracker.Entries());

        untracked.Description = "changed-without-tracking";
        Assert.Equal(0, await reader.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using BlobIntegrationDbContext verifier = CreateBlobContext();
        Assert.Equal("gears", (await verifier.Invoices.FirstAsync(x => x.Description == "gears", TestContext.Current.CancellationToken)).Description);
    }

    [Fact]
    public async Task Queries_DefaultTracking_TracksEntity_AndResolvesIdentityOnRepeatQuery()
    {
        await SeedInvoicesAsync();
        await using BlobIntegrationDbContext reader = CreateBlobContext();

        BlobInvoice first = await reader.Invoices.FirstAsync(x => x.Description == "gears", TestContext.Current.CancellationToken);
        Assert.Contains(reader.ChangeTracker.Entries<BlobInvoice>(), e => ReferenceEquals(e.Entity, first));

        BlobInvoice second = await reader.Invoices.FirstAsync(x => x.Description == "gears", TestContext.Current.CancellationToken);
        Assert.Same(first, second);
    }

    [Fact]
    public async Task ConcurrentUpdateFromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext seed = CreateBlobContext())
        {
            await seed.Invoices.AddAsync(new BlobInvoice { PartitionKey = "etag", RowKey = "shared", Description = "seed" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext contextA = CreateBlobContext();
        await using BlobIntegrationDbContext contextB = CreateBlobContext();

        BlobInvoice invoiceA = (await contextA.Invoices.FindAsync(Key("etag", "shared"), TestContext.Current.CancellationToken))!;
        BlobInvoice invoiceB = (await contextB.Invoices.FindAsync(Key("etag", "shared"), TestContext.Current.CancellationToken))!;

        invoiceA.Description = "from-a";
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        invoiceB.Description = "from-b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ETag_IsRefreshedAfterUpdate_SoSequentialSavesSucceed()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext seed = CreateBlobContext())
        {
            await seed.Invoices.AddAsync(new BlobInvoice { PartitionKey = "etag", RowKey = "sequential", Description = "v1" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext context = CreateBlobContext();
        BlobInvoice invoice = (await context.Invoices.FindAsync(Key("etag", "sequential"), TestContext.Current.CancellationToken))!;
        ETag originalEtag = invoice.ETag;

        invoice.Description = "v2";
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.NotEqual(originalEtag, invoice.ETag);

        invoice.Description = "v3";
        Assert.Equal(1, await context.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using BlobIntegrationDbContext reader = CreateBlobContext();
        Assert.Equal("v3", (await reader.Invoices.FindAsync(Key("etag", "sequential"), TestContext.Current.CancellationToken))!.Description);
    }

    [Fact]
    public async Task CustomBlobSerializer_ConfiguredThroughUseBlobStorage_RoundTripsEntities()
    {
        RecordingBlobSerializer serializer = new();
        await using (BlobIntegrationDbContext writer = CreateBlobContext(options => options.Serializer = serializer))
        {
            await writer.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await writer.Invoices.AddAsync(new BlobInvoice { PartitionKey = "serializer", RowKey = "s1", Category = "invoices", Description = "custom", Amount = 77, IsPaid = true }, TestContext.Current.CancellationToken);
            await writer.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext reader = CreateBlobContext(options => options.Serializer = serializer);
        BlobInvoice found = (await reader.Invoices.FindAsync(Key("serializer", "s1"), TestContext.Current.CancellationToken))!;

        Assert.Equal("custom", found.Description);
        Assert.Equal(77, found.Amount);
        Assert.True(found.IsPaid);
        Assert.NotEmpty(serializer.Tables);
    }

    [Fact]
    public async Task DependencyInjection_ParameterlessUseBlobStorage_ResolvesRegisteredBlobServiceClient()
    {
        ServiceCollection services = new();
        services.AddSingleton(new BlobServiceClient(azuriteFixture.ConnectionString));
        services.AddDbContext<BlobDiDbContext>(options => options.UseBlobStorage());

        await using ServiceProvider serviceProvider = services.BuildServiceProvider();

        try
        {
            await using (AsyncServiceScope scope = serviceProvider.CreateAsyncScope())
            {
                BlobDiDbContext context = scope.ServiceProvider.GetRequiredService<BlobDiDbContext>();
                Assert.True(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));

                await context.Invoices.AddAsync(new BlobInvoice { PartitionKey = "di", RowKey = "d1", Description = "from-di", Amount = 4 }, TestContext.Current.CancellationToken);
                Assert.Equal(1, await context.SaveChangesAsync(TestContext.Current.CancellationToken));
            }

            await using AsyncServiceScope verifyScope = serviceProvider.CreateAsyncScope();
            BlobDiDbContext verifier = verifyScope.ServiceProvider.GetRequiredService<BlobDiDbContext>();
            BlobInvoice found = (await verifier.Invoices.FindAsync(Key("di", "d1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("from-di", found.Description);
            Assert.Equal(4, found.Amount);
        }
        finally
        {
            await using AsyncServiceScope cleanupScope = serviceProvider.CreateAsyncScope();
            await cleanupScope.ServiceProvider.GetRequiredService<BlobDiDbContext>().Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task MixedContext_CanConnectEnsureCreatedSaveQueryAndEnsureDeleted()
    {
        await using BlobMixedIntegrationDbContext context = CreateMixedContext();

        Assert.True(await context.Database.CanConnectAsync(TestContext.Current.CancellationToken));
        Assert.True(await context.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));

        Assert.True(TableExists(context.RecordsTableName));
        Assert.True(await ContainerExistsAsync(context.InvoicesContainerName));
        Assert.True(await ContainerExistsAsync(context.AuditsContainerName));

        await context.Records.AddAsync(new BlobMixedRecord { PartitionKey = "mix", RowKey = "r1", Name = "table-row", Quantity = 1 }, TestContext.Current.CancellationToken);
        await context.Invoices.AddAsync(new BlobInvoice { PartitionKey = "mix", RowKey = "inv-1", Category = "invoices", Description = "block-row", Amount = 10 }, TestContext.Current.CancellationToken);
        await context.Audits.AddAsync(new BlobAuditEntry { PartitionKey = "mix", RowKey = "audit-1", Level = "info", Message = "append-row" }, TestContext.Current.CancellationToken);
        Assert.Equal(3, await context.SaveChangesAsync(TestContext.Current.CancellationToken));

        await using BlobMixedIntegrationDbContext reader = CreateMixedContext();

        BlobMixedRecord record = (await reader.Records.FindAsync(Key("mix", "r1"), TestContext.Current.CancellationToken))!;
        Assert.Equal("table-row", record.Name);

        BlobInvoice invoice = await reader.Invoices.SingleAsync(x => x.Category == "invoices", TestContext.Current.CancellationToken);
        Assert.Equal("block-row", invoice.Description);

        BlobAuditEntry audit = await reader.Audits.SingleAsync(x => x.Level == "info", TestContext.Current.CancellationToken);
        Assert.Equal("append-row", audit.Message);

        Assert.True(await context.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken));

        Assert.False(TableExists(context.RecordsTableName));
        Assert.False(await ContainerExistsAsync(context.InvoicesContainerName));
        Assert.False(await ContainerExistsAsync(context.AuditsContainerName));
    }

    [Fact]
    public async Task SaveChangesAsync_MissingContainer_ThrowsDbUpdateExceptionNotConcurrencyException()
    {
        // Do NOT call EnsureBlobSchemaAsync so the container does not exist.
        await using BlobIntegrationDbContext context = CreateBlobContext(options => options.CreateContainerIfNotExists = CreateIfNotExistsMode.Disabled);

        BlobInvoice invoice = new() { PartitionKey = "missing", RowKey = "inv-1", Description = "updated", ETag = ETag.All };
        context.Invoices.Attach(invoice);
        context.Entry(invoice).State = EntityState.Modified;

        DbUpdateException exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => context.SaveChangesAsync(TestContext.Current.CancellationToken));

        Assert.IsNotType<DbUpdateConcurrencyException>(exception);
    }

    [Fact]
    public async Task ConcurrentDeleteFromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext seed = CreateBlobContext())
        {
            await seed.Invoices.AddAsync(new BlobInvoice { PartitionKey = "del-etag", RowKey = "shared", Description = "seed" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext contextA = CreateBlobContext();
        await using BlobIntegrationDbContext contextB = CreateBlobContext();

        BlobInvoice invoiceA = (await contextA.Invoices.FindAsync(Key("del-etag", "shared"), TestContext.Current.CancellationToken))!;
        BlobInvoice invoiceB = (await contextB.Invoices.FindAsync(Key("del-etag", "shared"), TestContext.Current.CancellationToken))!;

        contextA.Invoices.Remove(invoiceA);
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        contextB.Invoices.Remove(invoiceB);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BlobOnlyContext_ZeroConfigWithoutOnModelCreating_PersistsAndQueriesBlobsAsync()
    {
        DbContextOptions<BlobZeroConfigDbContext> options = new DbContextOptionsBuilder<BlobZeroConfigDbContext>()
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .Options;

        await using BlobZeroConfigDbContext setup = new(options);
        try
        {
            Assert.True(await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
            Assert.True(await ContainerExistsAsync("bsizeroconfiginvoices"));

            await setup.BsiZeroConfigInvoices.AddAsync(
                new BlobInvoice { PartitionKey = "zero", RowKey = "inv-1", Category = "invoices", Region = "east", Description = "zero-config", Amount = 99 },
                TestContext.Current.CancellationToken);
            Assert.Equal(1, await setup.SaveChangesAsync(TestContext.Current.CancellationToken));

            await using BlobZeroConfigDbContext reader = new(options);
            BlobInvoice? found = await reader.BsiZeroConfigInvoices.FindAsync(Key("zero", "inv-1"), TestContext.Current.CancellationToken);
            Assert.NotNull(found);
            Assert.Equal("zero-config", found.Description);
            Assert.Equal(99, found.Amount);

            BlobInvoice queried = await reader.BsiZeroConfigInvoices
                .SingleAsync(x => x.Category == "invoices", TestContext.Current.CancellationToken);
            Assert.Equal("inv-1", queried.RowKey);
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task MixedContext_WithAttributesAndZeroOnModelCreating_PersistsAndQueriesAllBackendsAsync()
    {
        DbContextOptions<BlobAttributedMixedDbContext> options = new DbContextOptionsBuilder<BlobAttributedMixedDbContext>()
            .UseBlobStorage(azuriteFixture.ConnectionString)
            .UseTableStorage(azuriteFixture.ConnectionString)
            .Options;

        await using BlobAttributedMixedDbContext setup = new(options);
        try
        {
            Assert.True(await setup.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken));
            Assert.True(TableExists("BsiAttrMixedRecords"));
            Assert.True(await ContainerExistsAsync("bsiattrmixedinvoices"));
            Assert.True(await ContainerExistsAsync("bsiattrmixedaudits"));

            await setup.Records.AddAsync(
                new BlobMixedRecord { PartitionKey = "attr", RowKey = "r1", Name = "attr-table", Quantity = 7 },
                TestContext.Current.CancellationToken);
            await setup.Invoices.AddAsync(
                new BlobInvoice { PartitionKey = "attr", RowKey = "i1", Category = "invoices", Description = "attr-blob", Amount = 15 },
                TestContext.Current.CancellationToken);
            await setup.Audits.AddAsync(
                new BlobAuditEntry { PartitionKey = "attr", RowKey = "a1", Level = "info", Message = "attr-append" },
                TestContext.Current.CancellationToken);
            Assert.Equal(3, await setup.SaveChangesAsync(TestContext.Current.CancellationToken));

            await using BlobAttributedMixedDbContext reader = new(options);

            BlobMixedRecord record = (await reader.Records.FindAsync(Key("attr", "r1"), TestContext.Current.CancellationToken))!;
            Assert.Equal("attr-table", record.Name);

            BlobInvoice invoice = await reader.Invoices.SingleAsync(x => x.Category == "invoices", TestContext.Current.CancellationToken);
            Assert.Equal("attr-blob", invoice.Description);

            BlobAuditEntry audit = await reader.Audits.SingleAsync(x => x.Level == "info", TestContext.Current.CancellationToken);
            Assert.Equal("attr-append", audit.Message);
        }
        finally
        {
            await setup.Database.EnsureDeletedAsync(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task AppendBlobs_ConcurrentUpdateFromStaleContext_ThrowsDbUpdateConcurrencyException()
    {
        await EnsureBlobSchemaAsync();

        await using (BlobIntegrationDbContext seed = CreateBlobContext())
        {
            await seed.Audits.AddAsync(new BlobAuditEntry { PartitionKey = "append-etag", RowKey = "shared", Level = "info", Message = "seed" }, TestContext.Current.CancellationToken);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using BlobIntegrationDbContext contextA = CreateBlobContext();
        await using BlobIntegrationDbContext contextB = CreateBlobContext();

        BlobAuditEntry auditA = (await contextA.Audits.FindAsync(Key("append-etag", "shared"), TestContext.Current.CancellationToken))!;
        BlobAuditEntry auditB = (await contextB.Audits.FindAsync(Key("append-etag", "shared"), TestContext.Current.CancellationToken))!;

        auditA.Message = "from-a";
        await contextA.SaveChangesAsync(TestContext.Current.CancellationToken);

        auditB.Message = "from-b";
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => contextB.SaveChangesAsync(TestContext.Current.CancellationToken));
    }
}
