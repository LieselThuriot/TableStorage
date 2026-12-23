using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Tests.Infrastructure;
using TableStorage.Tests.Polymorphism;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class EfCoreSyncAndEdgeCaseTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..16];

    public override async ValueTask DisposeAsync()
    {
        await using (IntegrationDbContext tableCtx = CreateTableContext())
        {
            await tableCtx.Database.EnsureDeletedAsync();
        }

        await using (BlobIntegrationDbContext blobCtx = CreateBlobContext())
        {
            await blobCtx.Database.EnsureDeletedAsync();
        }

        await using (SyncTphBlobDbContext tphCtx = CreateSyncTphBlobContext())
        {
            await tphCtx.Database.EnsureDeletedAsync();
        }

        await base.DisposeAsync();
    }

    private IntegrationDbContext CreateTableContext()
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, IntegrationModelCacheKeyFactory>()
            .Options;

        return new IntegrationDbContext(options, _suffix);
    }

    private BlobIntegrationDbContext CreateBlobContext()
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseBlobStorage(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, BlobIntegrationModelCacheKeyFactory>()
            .Options;

        return new BlobIntegrationDbContext(options, _suffix);
    }

    private SyncTphBlobDbContext CreateSyncTphBlobContext()
    {
        DbContextOptions options = new DbContextOptionsBuilder()
            .UseBlobStorage(ConnectionString)
            .ReplaceService<IModelCacheKeyFactory, BlobIntegrationModelCacheKeyFactory>()
            .Options;

        return new SyncTphBlobDbContext(options, _suffix);
    }

    [Fact]
    public void TableStorageEfCore_SyncQueries_AnyCountLongCountToList_WorkCorrectly()
    {
        using IntegrationDbContext setup = CreateTableContext();
        setup.Database.EnsureCreated();

        setup.Items.AddRange(
            new IntegrationItem { PartitionKey = "p1", RowKey = "r1", Name = "alpha", Quantity = 1, IsActive = true },
            new IntegrationItem { PartitionKey = "p1", RowKey = "r2", Name = "beta", Quantity = 5, IsActive = true },
            new IntegrationItem { PartitionKey = "p2", RowKey = "r1", Name = "gamma", Quantity = 10, IsActive = false });
        Assert.Equal(3, setup.SaveChanges());

        using IntegrationDbContext reader = CreateTableContext();

        Assert.True(reader.Items.Any());
        Assert.True(reader.Items.Any(x => x.Name == "beta"));
        Assert.False(reader.Items.Any(x => x.Name == "nonexistent"));

        Assert.Equal(3, reader.Items.Count());
        Assert.Equal(2, reader.Items.Count(x => x.IsActive));

        Assert.Equal(3L, reader.Items.LongCount());
        Assert.Equal(1L, reader.Items.LongCount(x => x.Quantity >= 10));

        List<IntegrationItem> active = [.. reader.Items.Where(x => x.IsActive)];
        Assert.Equal(2, active.Count);
        Assert.All(active, item => Assert.True(item.IsActive));
    }

    [Fact]
    public async Task TableStorageTransactionManager_AsyncMethods_ThrowNotSupportedAndResetStateIsNoOp()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TableStorageTransactionManager manager = new();

        Assert.Null(manager.CurrentTransaction);
        await Assert.ThrowsAsync<NotSupportedException>(() => manager.BeginTransactionAsync(ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => manager.CommitTransactionAsync(ct));
        await Assert.ThrowsAsync<NotSupportedException>(() => manager.RollbackTransactionAsync(ct));
        await manager.ResetStateAsync(ct);

        await using IntegrationDbContext context = CreateTableContext();
        await Assert.ThrowsAsync<NotSupportedException>(() => context.Database.BeginTransactionAsync(ct));
    }

    [Fact]
    public void TableStorageTransactionManager_SyncMethods_ThrowNotSupportedAndResetStateIsNoOp()
    {
        TableStorageTransactionManager manager = new();

        Assert.Null(manager.CurrentTransaction);
        Assert.Throws<NotSupportedException>(() => manager.BeginTransaction());
        Assert.Throws<NotSupportedException>(() => manager.CommitTransaction());
        Assert.Throws<NotSupportedException>(() => manager.RollbackTransaction());
        manager.ResetState();

        using IntegrationDbContext context = CreateTableContext();
        Assert.Throws<NotSupportedException>(() => context.Database.BeginTransaction());
    }

    [Fact]
    public async Task TableStorageEfCore_CanConnectAsync_ReturnsFalseForInvalidCredentials()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TableServiceClient invalidClient = CreateInvalidCredentialTableClient();

        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(invalidClient)
            .ReplaceService<IModelCacheKeyFactory, IntegrationModelCacheKeyFactory>()
            .Options;

        await using IntegrationDbContext context = new(options, _suffix);
        Assert.False(await context.Database.CanConnectAsync(ct));
    }

    [Fact]
    public void TableStorageEfCore_CanConnect_Sync_ReturnsFalseForInvalidCredentials()
    {
        TableServiceClient invalidClient = CreateInvalidCredentialTableClient();

        DbContextOptions options = new DbContextOptionsBuilder()
            .UseTableStorage(invalidClient)
            .ReplaceService<IModelCacheKeyFactory, IntegrationModelCacheKeyFactory>()
            .Options;

        using IntegrationDbContext context = new(options, _suffix);
        Assert.False(context.Database.CanConnect());
    }

    private TableServiceClient CreateInvalidCredentialTableClient()
    {
        TableClientOptions clientOptions = new();
        clientOptions.Retry.MaxRetries = 0;

        Uri azuriteTableUri = new TableServiceClient(ConnectionString).Uri;
        return new TableServiceClient(
            azuriteTableUri,
            new TableSharedKeyCredential("devstoreaccount1", Convert.ToBase64String(new byte[32])),
            clientOptions);
    }

    [Fact]
    public void BlobStorageEfCore_SyncSaveChanges_EnsureCreated_And_EnsureDeleted_WorkEndToEnd()
    {
        using BlobIntegrationDbContext context = CreateBlobContext();

        Assert.True(context.Database.EnsureCreated());
        Assert.False(context.Database.EnsureCreated());

        // Sync Add
        context.Invoices.Add(new BlobInvoice
        {
            PartitionKey = "p1",
            RowKey = "r1",
            Category = "books",
            Region = "eu",
            Description = "v1",
            Amount = 10,
        });
        Assert.Equal(1, context.SaveChanges());

        // Sync Find + Modify + SaveChanges
        using (BlobIntegrationDbContext updater = CreateBlobContext())
        {
            BlobInvoice? found = updater.Invoices.Find("p1", "r1");
            Assert.NotNull(found);
            Assert.Equal("v1", found.Description);

            found.Description = "v2";
            found.Amount = 25;
            Assert.Equal(1, updater.SaveChanges());
        }

        // Verify updated & Sync Delete
        using (BlobIntegrationDbContext deleter = CreateBlobContext())
        {
            BlobInvoice? found = deleter.Invoices.Find("p1", "r1");
            Assert.NotNull(found);
            Assert.Equal("v2", found.Description);
            Assert.Equal(25, found.Amount);

            deleter.Invoices.Remove(found);
            Assert.Equal(1, deleter.SaveChanges());
        }

        using (BlobIntegrationDbContext verifier = CreateBlobContext())
        {
            Assert.Null(verifier.Invoices.Find("p1", "r1"));
        }

        // Sync EnsureDeleted returns true when containers existed, false when already deleted.
        Assert.True(context.Database.EnsureDeleted());
        Assert.False(context.Database.EnsureDeleted());
    }

    [Fact]
    public void BlobStorageEfCore_SyncTph_SaveQueryAndPointRead_ReturnConcreteTypes()
    {
        using SyncTphBlobDbContext writer = CreateSyncTphBlobContext();
        writer.Database.EnsureCreated();

        writer.Records.AddRange(
            new PolyBlobCustomer { PartitionKey = "p1", RowKey = "c1", Region = "eu", Name = "Alice", Credit = 150 },
            new PolyBlobOrder { PartitionKey = "p1", RowKey = "o1", Region = "us", Total = 88.5, Items = 4 });
        Assert.Equal(2, writer.SaveChanges());

        using SyncTphBlobDbContext reader = CreateSyncTphBlobContext();

        // Sync point-read via Find
        PolyBlobBase? foundCustomer = reader.Records.Find("p1", "c1");
        PolyBlobCustomer customer = Assert.IsType<PolyBlobCustomer>(foundCustomer);
        Assert.Equal("Alice", customer.Name);
        Assert.Equal(150, customer.Credit);

        PolyBlobBase? foundOrder = reader.Records.Find("p1", "o1");
        PolyBlobOrder order = Assert.IsType<PolyBlobOrder>(foundOrder);
        Assert.Equal(88.5, order.Total);
        Assert.Equal(4, order.Items);

        Assert.Null(reader.Records.Find("p1", "missing"));

        // Sync TPH queries
        List<PolyBlobBase> all = [.. reader.Records];
        Assert.Equal(2, all.Count);
        Assert.Single(all.OfType<PolyBlobCustomer>());
        Assert.Single(all.OfType<PolyBlobOrder>());

        List<PolyBlobCustomer> customersOnly = [.. reader.Records.OfType<PolyBlobCustomer>()];
        Assert.Single(customersOnly);
        Assert.Equal("Alice", customersOnly[0].Name);
    }

    [Fact]
    public void BlobStorageEntityTypeValidator_RejectsInvalidModels()
    {
        // 1. Entity missing [TableSet] attribute
        using (InvalidNoTableSetBlobDbContext ctx = new(new DbContextOptionsBuilder<InvalidNoTableSetBlobDbContext>().UseBlobStorage(ConnectionString).Options))
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ctx.Model);
            Assert.Contains("[TableSet]", ex.Message, StringComparison.Ordinal);
        }

        // 2. Entity with invalid (non-composite) primary key
        using (InvalidKeyBlobDbContext ctx = new(new DbContextOptionsBuilder<InvalidKeyBlobDbContext>().UseBlobStorage(ConnectionString).Options))
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ctx.Model);
            Assert.Contains("composite primary key", ex.Message, StringComparison.Ordinal);
        }

        // 3. Entity with empty/whitespace container name
        using (InvalidEmptyContainerBlobDbContext ctx = new(new DbContextOptionsBuilder<InvalidEmptyContainerBlobDbContext>().UseBlobStorage(ConnectionString).Options))
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ctx.Model);
            Assert.Contains("non-empty blob container name", ex.Message, StringComparison.Ordinal);
        }

        // 4. Entity with SupportBlobs = false mapped to AppendBlobContainer
        using (InvalidAppendBlobDbContext ctx = new(new DbContextOptionsBuilder<InvalidAppendBlobDbContext>().UseBlobStorage(ConnectionString).Options))
        {
            InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => ctx.Model);
            Assert.Contains("SupportBlobs = true", ex.Message, StringComparison.Ordinal);
        }
    }

    private sealed class SyncTphBlobDbContext(DbContextOptions options, string suffix) : DbContext(options), IBlobSuffixedContext
    {
        public string Suffix { get; } = suffix;
        public DbSet<PolyBlobBase> Records => Set<PolyBlobBase>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<PolyBlobBase>().ToBlobContainer($"bsisynctph{Suffix}");
    }

    private sealed class UnattributedBlobEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
    }

    private sealed class InvalidNoTableSetBlobDbContext(DbContextOptions<InvalidNoTableSetBlobDbContext> options) : DbContext(options)
    {
        public DbSet<UnattributedBlobEntity> Entities => Set<UnattributedBlobEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<UnattributedBlobEntity>(entity =>
            {
                entity.HasKey(x => new { x.PartitionKey, x.RowKey });
                entity.ToBlobContainer("invalidnotableset");
            });
        }
    }

    private sealed class InvalidKeyBlobDbContext(DbContextOptions<InvalidKeyBlobDbContext> options) : DbContext(options)
    {
        public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BlobInvoice>(entity =>
            {
                entity.HasKey(x => x.PartitionKey);
                entity.ToBlobContainer("invalidkeycontainer");
            });
        }
    }

    private sealed class InvalidEmptyContainerBlobDbContext(DbContextOptions<InvalidEmptyContainerBlobDbContext> options) : DbContext(options)
    {
        public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BlobInvoice>(entity =>
            {
                entity.ToBlobContainer("placeholder");
                entity.Metadata.SetAnnotation(TableStorage.EntityFrameworkCore.Metadata.TableStorageAnnotationNames.BlobContainerName, "   ");
            });
        }
    }

    private sealed class InvalidAppendBlobDbContext(DbContextOptions<InvalidAppendBlobDbContext> options) : DbContext(options)
    {
        public DbSet<BlobPlainEntity> Entities => Set<BlobPlainEntity>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BlobPlainEntity>(entity =>
            {
                entity.ToAppendBlobContainer("invalidappend");
            });
        }
    }
}
