using System.Text.Json;
using System.Text.Json.Nodes;
using Azure;
using Azure.Data.Tables;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class BlobStorageMigrationsIntegrationTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private static string NewSuffix() => Guid.NewGuid().ToString("N")[..12];

    private BlobServiceClient CreateBlobServiceClient() => new(ConnectionString);

    private TableServiceClient CreateTableServiceClient() => new(ConnectionString);

    private async Task<bool> ContainerExistsAsync(string containerName, CancellationToken cancellationToken)
        => (await CreateBlobServiceClient().GetBlobContainerClient(containerName).ExistsAsync(cancellationToken)).Value;

    private bool TableExists(string tableName)
        => CreateTableServiceClient().Query(filter: $"TableName eq '{tableName}'").Any();

    private async Task TryDeleteContainersAsync(params string[] containerNames)
    {
        BlobServiceClient serviceClient = CreateBlobServiceClient();
        foreach (string containerName in containerNames)
        {
            try
            {
                _ = await serviceClient.DeleteBlobContainerAsync(containerName, cancellationToken: CancellationToken.None);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Container does not exist.
            }
        }
    }

    private async Task TryDeleteTablesAsync(params string[] tableNames)
    {
        TableServiceClient serviceClient = CreateTableServiceClient();
        foreach (string tableName in tableNames)
        {
            try
            {
                _ = await serviceClient.DeleteTableAsync(tableName, CancellationToken.None);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Table does not exist.
            }
        }
    }

    private DbContextOptions<TContext> BuildBlobOnlyOptions<TContext>(
        string historyContainerName,
        Action<BlobStorageDbContextOptionsBuilder>? configure = null)
        where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>()
            .UseBlobStorage(
                ConnectionString,
                options => options.CreateContainerIfNotExists = CreateIfNotExistsMode.Disabled,
                blobStorageOptionsAction: builder =>
                {
                    builder.MigrationsHistoryContainer(historyContainerName);
                    configure?.Invoke(builder);
                })
            .ReplaceService<IModelCacheKeyFactory, BlobMigrationModelCacheKeyFactory>()
            .Options;

    [Fact]
    public async Task BlobOnlyContext_LifecycleOperationsAndRollback_PersistHistoryInBlobContainer()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyContainer = $"migblobhist{suffix}";

        await using BlobOpsMigrationDbContext context = new(BuildBlobOnlyOptions<BlobOpsMigrationDbContext>(historyContainer), suffix);
        string invoicesCopy = $"{context.InvoicesContainerName}copy";
        string invoicesRenamed = $"{context.InvoicesContainerName}ren";
        string auditsCopy = $"{context.AuditsContainerName}copy";
        string auditsRenamed = $"{context.AuditsContainerName}ren";

        try
        {
            IStorageMigrationHistoryRepository historyRepository = context.GetService<IStorageMigrationHistoryRepository>();
            Assert.IsType<BlobStorageMigrationHistoryRepository>(historyRepository);
            Assert.False(await historyRepository.ExistsAsync(ct));
            Assert.Equal(
                ["001_CreateContainers", "002_UpdateAndTransform", "003_CopyAndRename", "004_DeleteReceipts"],
                await context.Database.GetPendingStorageMigrationsAsync(ct));

            await context.Database.MigrateStorageAsync("001_CreateContainers", ct);

            Assert.True(await ContainerExistsAsync(historyContainer, ct));
            Assert.True(await ContainerExistsAsync(context.InvoicesContainerName, ct));
            Assert.True(await ContainerExistsAsync(context.AuditsContainerName, ct));
            Assert.True(await ContainerExistsAsync(context.ReceiptsContainerName, ct));

            BlobContainerClient historyClient = CreateBlobServiceClient().GetBlobContainerClient(historyContainer);
            List<string> historyBlobs = [];
            await foreach (BlobItem item in historyClient.GetBlobsAsync(cancellationToken: ct))
            {
                historyBlobs.Add(item.Name);
            }

            Assert.Contains(historyBlobs, name => name.EndsWith("/001_CreateContainers.json", StringComparison.Ordinal));

            await context.Invoices.AddRangeAsync(
                new BlobInvoice { PartitionKey = "acme", RowKey = "inv-1", Category = "invoices", Region = "north", Description = "widgets", Amount = 100 },
                new BlobInvoice { PartitionKey = "acme", RowKey = "inv-2", Category = "refunds", Region = "south", Description = "skip", Amount = 50 });
            await context.Audits.AddAsync(
                new BlobAuditEntry { PartitionKey = "sys", RowKey = "aud-1", Level = "info", Message = "boot" },
                ct);
            _ = await context.SaveChangesAsync(ct);

            BlobContainerClient auditsClient = CreateBlobServiceClient().GetBlobContainerClient(context.AuditsContainerName);
            string auditBlobName = await GetSingleBlobNameAsync(auditsClient, ct);
            AppendBlobClient auditAppendBlob = auditsClient.GetAppendBlobClient(auditBlobName);
            _ = await auditAppendBlob.SetMetadataAsync(new Dictionary<string, string> { ["origin"] = "audit" }, cancellationToken: ct);

            await context.Database.MigrateStorageAsync("002_UpdateAndTransform", ct);

            BlobContainerClient invoicesClient = CreateBlobServiceClient().GetBlobContainerClient(context.InvoicesContainerName);
            List<BlobItem> invoiceBlobs = [];
            await foreach (BlobItem item in invoicesClient.GetBlobsAsync(BlobTraits.Metadata | BlobTraits.Tags, cancellationToken: ct))
            {
                invoiceBlobs.Add(item);
            }

            Assert.Equal(2, invoiceBlobs.Count);
            BlobItem inv1Blob = Assert.Single(invoiceBlobs, b => b.Name.Contains("inv-1", StringComparison.Ordinal));
            BlobItem inv2Blob = Assert.Single(invoiceBlobs, b => b.Name.Contains("inv-2", StringComparison.Ordinal));

            IDictionary<string, string> inv1Tags = (await invoicesClient.GetBlobClient(inv1Blob.Name).GetTagsAsync(cancellationToken: ct)).Value.Tags;
            IDictionary<string, string> inv2Tags = (await invoicesClient.GetBlobClient(inv2Blob.Name).GetTagsAsync(cancellationToken: ct)).Value.Tags;
            Assert.Equal("migrated", inv1Tags["MigrationState"]);
            Assert.False(inv2Tags.ContainsKey("MigrationState"));

            BlobProperties inv1Props = (await invoicesClient.GetBlobClient(inv1Blob.Name).GetPropertiesAsync(cancellationToken: ct)).Value;
            BlobProperties inv2Props = (await invoicesClient.GetBlobClient(inv2Blob.Name).GetPropertiesAsync(cancellationToken: ct)).Value;
            Assert.Equal("v2", inv1Props.Metadata["schema"]);
            Assert.False(inv2Props.Metadata.ContainsKey("schema"));

            await using (BlobOpsMigrationDbContext reader = new(BuildBlobOnlyOptions<BlobOpsMigrationDbContext>(historyContainer), suffix))
            {
                BlobInvoice? transformed = await reader.Invoices.FindAsync(["acme", "inv-1"], ct);
                BlobInvoice? untouched = await reader.Invoices.FindAsync(["acme", "inv-2"], ct);
                Assert.NotNull(transformed);
                Assert.Equal("widgets-transformed", transformed.Description);
                Assert.NotNull(untouched);
                Assert.Equal("skip", untouched.Description);
            }

            await context.Database.MigrateStorageAsync("003_CopyAndRename", ct);

            Assert.True(await ContainerExistsAsync(context.InvoicesContainerName, ct));
            Assert.False(await ContainerExistsAsync(invoicesCopy, ct));
            Assert.True(await ContainerExistsAsync(invoicesRenamed, ct));

            Assert.True(await ContainerExistsAsync(context.AuditsContainerName, ct));
            Assert.False(await ContainerExistsAsync(auditsCopy, ct));
            Assert.True(await ContainerExistsAsync(auditsRenamed, ct));

            BlobContainerClient renamedInvoicesClient = CreateBlobServiceClient().GetBlobContainerClient(invoicesRenamed);
            BlobClient renamedInv1 = renamedInvoicesClient.GetBlobClient(inv1Blob.Name);
            BlobProperties renamedInv1Props = (await renamedInv1.GetPropertiesAsync(cancellationToken: ct)).Value;
            Assert.Equal(BlobType.Block, renamedInv1Props.BlobType);
            Assert.Equal("v2", renamedInv1Props.Metadata["schema"]);
            IDictionary<string, string> renamedInv1Tags = (await renamedInv1.GetTagsAsync(cancellationToken: ct)).Value.Tags;
            Assert.Equal("migrated", renamedInv1Tags["MigrationState"]);

            BlobContainerClient renamedAuditsClient = CreateBlobServiceClient().GetBlobContainerClient(auditsRenamed);
            BlobClient renamedAudit = renamedAuditsClient.GetBlobClient(auditBlobName);
            BlobProperties renamedAuditProps = (await renamedAudit.GetPropertiesAsync(cancellationToken: ct)).Value;
            Assert.Equal(BlobType.Append, renamedAuditProps.BlobType);
            Assert.Equal("audit", renamedAuditProps.Metadata["origin"]);
            IDictionary<string, string> renamedAuditTags = (await renamedAudit.GetTagsAsync(cancellationToken: ct)).Value.Tags;
            Assert.Equal("info", renamedAuditTags["Level"]);
            string originalAuditContent = (await auditsClient.GetBlobClient(auditBlobName).DownloadContentAsync(ct)).Value.Content.ToString();
            string copiedAuditContent = (await renamedAudit.DownloadContentAsync(ct)).Value.Content.ToString();
            Assert.Equal(originalAuditContent, copiedAuditContent);

            await context.Database.MigrateStorageAsync("004_DeleteReceipts", ct);

            Assert.False(await ContainerExistsAsync(context.ReceiptsContainerName, ct));
            Assert.Equal(
                ["001_CreateContainers", "002_UpdateAndTransform", "003_CopyAndRename", "004_DeleteReceipts"],
                await context.Database.GetAppliedStorageMigrationsAsync(ct));

            await context.Database.MigrateStorageAsync(StorageMigration.InitialDatabase, ct);

            Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.False(await ContainerExistsAsync(context.InvoicesContainerName, ct));
            Assert.False(await ContainerExistsAsync(context.AuditsContainerName, ct));
            Assert.False(await ContainerExistsAsync(context.ReceiptsContainerName, ct));
            Assert.False(await ContainerExistsAsync(invoicesRenamed, ct));
            Assert.False(await ContainerExistsAsync(auditsRenamed, ct));
        }
        finally
        {
            await TryDeleteContainersAsync(
                context.InvoicesContainerName,
                context.AuditsContainerName,
                context.ReceiptsContainerName,
                invoicesCopy,
                invoicesRenamed,
                auditsCopy,
                auditsRenamed,
                historyContainer);
        }
    }

    [Fact]
    public async Task BlobOnlyContext_ConcurrentMigrateAsync_AppliesMigrationOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyContainer = $"migblobhist{suffix}";

        await using ConcurrentBlobMigrationDbContext context1 = new(BuildBlobOnlyOptions<ConcurrentBlobMigrationDbContext>(historyContainer), suffix);
        await using ConcurrentBlobMigrationDbContext context2 = new(BuildBlobOnlyOptions<ConcurrentBlobMigrationDbContext>(historyContainer), suffix);

        try
        {
            await Task.WhenAll(
                context1.Database.MigrateStorageAsync(cancellationToken: ct),
                context2.Database.MigrateStorageAsync(cancellationToken: ct));

            Assert.Equal(1, context1.FirstMigrationRuns + context2.FirstMigrationRuns);
            Assert.Equal(["001_Delayed", "002_Final"], await context1.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.Equal(["001_Delayed", "002_Final"], await context2.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.True(await ContainerExistsAsync(context1.InvoicesContainerName, ct));
        }
        finally
        {
            await TryDeleteContainersAsync(context1.InvoicesContainerName, historyContainer);
        }
    }

    [Fact]
    public async Task BlobHistoryLock_BlocksOthersUntilReleased()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyContainer = $"migblobhist{suffix}";

        await using BlobLockDbContext context = new(BuildBlobOnlyOptions<BlobLockDbContext>(historyContainer), suffix);

        try
        {
            IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();
            Assert.IsType<BlobStorageMigrationHistoryRepository>(repository);

            IAsyncDisposable held = await repository.AcquireLockAsync(TimeSpan.Zero, ct);
            _ = await Assert.ThrowsAsync<TimeoutException>(() => repository.AcquireLockAsync(TimeSpan.FromMilliseconds(300), ct));
            Assert.Empty(await repository.GetAppliedMigrationsAsync(ct));

            Task<IAsyncDisposable> waiting = repository.AcquireLockAsync(TimeSpan.FromSeconds(30), ct);
            await held.DisposeAsync();
            await (await waiting).DisposeAsync();

            BlobContainerClient container = CreateBlobServiceClient().GetBlobContainerClient(historyContainer);
            Assert.Empty(await GetBlobNamesAsync(container, ct));
        }
        finally
        {
            await TryDeleteContainersAsync(historyContainer);
        }
    }

    [Fact]
    public async Task BlobHistoryLock_ExpiredLockIsTakenOverAndNotReleasedByStaleHolder()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyContainer = $"migblobhist{suffix}";

        await using BlobLockDbContext context = new(BuildBlobOnlyOptions<BlobLockDbContext>(historyContainer), suffix);

        try
        {
            IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();

            IAsyncDisposable stale = await repository.AcquireLockAsync(TimeSpan.Zero, ct);

            BlobContainerClient container = CreateBlobServiceClient().GetBlobContainerClient(historyContainer);
            string lockBlobName = await GetSingleBlobNameAsync(container, ct);
            BlobClient lockBlob = container.GetBlobClient(lockBlobName);
            JsonObject lockJson = JsonNode.Parse((await lockBlob.DownloadContentAsync(ct)).Value.Content.ToString())!.AsObject();
            string staleLockId = lockJson["LockId"]!.GetValue<string>();
            lockJson["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddMinutes(-1);
            _ = await lockBlob.UploadAsync(BinaryData.FromString(lockJson.ToJsonString()), overwrite: true, cancellationToken: ct);

            IAsyncDisposable current = await repository.AcquireLockAsync(TimeSpan.Zero, ct);

            await stale.DisposeAsync();

            JsonObject remainingJson = JsonNode.Parse((await lockBlob.DownloadContentAsync(ct)).Value.Content.ToString())!.AsObject();
            Assert.NotEqual(staleLockId, remainingJson["LockId"]!.GetValue<string>());

            await current.DisposeAsync();
            Assert.Empty(await GetBlobNamesAsync(container, ct));
        }
        finally
        {
            await TryDeleteContainersAsync(historyContainer);
        }
    }

    [Fact]
    public async Task MixedTableAndBlobContext_UsesTableHistoryAndMigratesBothStores()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigMixHist{suffix}";
        string unusedBlobHistoryContainer = $"migmixblobhist{suffix}";

        DbContextOptions<MixedMigrationDbContext> options = new DbContextOptionsBuilder<MixedMigrationDbContext>()
            .UseTableStorage(
                ConnectionString,
                tableOptions => tableOptions.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled,
                tableBuilder => tableBuilder.MigrationsHistoryTable(historyTable))
            .UseBlobStorage(
                ConnectionString,
                blobOptions => blobOptions.CreateContainerIfNotExists = CreateIfNotExistsMode.Disabled,
                blobStorageOptionsAction: blobBuilder => blobBuilder.MigrationsHistoryContainer(unusedBlobHistoryContainer))
            .ReplaceService<IModelCacheKeyFactory, BlobMigrationModelCacheKeyFactory>()
            .Options;

        await using MixedMigrationDbContext context = new(options, suffix);

        try
        {
            IStorageMigrationHistoryRepository selectedHistoryRepository = context
                .GetService<IEnumerable<IStorageMigrationHistoryRepository>>()
                .Where(r => r.IsAvailable)
                .OrderByDescending(r => r.Priority)
                .First();
            Assert.IsType<TableStorageMigrationHistoryRepository>(selectedHistoryRepository);

            await context.Database.MigrateStorageAsync(cancellationToken: ct);

            Assert.Equal(["001_CreateAllStores"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.True(TableExists(historyTable));
            Assert.False(await ContainerExistsAsync(unusedBlobHistoryContainer, ct));
            Assert.True(TableExists(context.RecordsTableName));
            Assert.True(await ContainerExistsAsync(context.InvoicesContainerName, ct));
            Assert.True(await ContainerExistsAsync(context.AuditsContainerName, ct));

            await context.Records.AddAsync(new BlobMixedRecord { PartitionKey = "t1", RowKey = "r1", Name = "TableRow", Quantity = 5 }, ct);
            await context.Invoices.AddAsync(new BlobInvoice { PartitionKey = "b1", RowKey = "i1", Category = "invoices", Region = "east", Description = "BlobRow", Amount = 42 }, ct);
            await context.Audits.AddAsync(new BlobAuditEntry { PartitionKey = "a1", RowKey = "e1", Level = "warn", Message = "AppendRow" }, ct);
            _ = await context.SaveChangesAsync(ct);

            await using (MixedMigrationDbContext reader = new(options, suffix))
            {
                BlobMixedRecord? record = await reader.Records.FindAsync(["t1", "r1"], ct);
                BlobInvoice? invoice = await reader.Invoices.FindAsync(["b1", "i1"], ct);
                BlobAuditEntry? audit = await reader.Audits.FindAsync(["a1", "e1"], ct);

                Assert.NotNull(record);
                Assert.Equal("TableRow", record.Name);
                Assert.NotNull(invoice);
                Assert.Equal("BlobRow", invoice.Description);
                Assert.NotNull(audit);
                Assert.Equal("AppendRow", audit.Message);
            }

            await context.Database.MigrateStorageAsync(StorageMigration.InitialDatabase, ct);

            Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.False(TableExists(context.RecordsTableName));
            Assert.False(await ContainerExistsAsync(context.InvoicesContainerName, ct));
            Assert.False(await ContainerExistsAsync(context.AuditsContainerName, ct));
        }
        finally
        {
            await TryDeleteTablesAsync(context.RecordsTableName, historyTable);
            await TryDeleteContainersAsync(context.InvoicesContainerName, context.AuditsContainerName, unusedBlobHistoryContainer);
        }
    }

    private static async Task<List<string>> GetBlobNamesAsync(BlobContainerClient container, CancellationToken cancellationToken)
    {
        List<string> names = [];
        await foreach (BlobItem item in container.GetBlobsAsync(cancellationToken: cancellationToken))
        {
            names.Add(item.Name);
        }

        return names;
    }

    private static async Task<string> GetSingleBlobNameAsync(BlobContainerClient container, CancellationToken cancellationToken)
        => Assert.Single(await GetBlobNamesAsync(container, cancellationToken));

    private interface ISuffixedBlobMigrationContext
    {
        public string Suffix { get; }
    }

    private sealed class BlobMigrationModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
    {
        public override object Create(DbContext context, bool designTime)
            => (base.Create(context, designTime), (context as ISuffixedBlobMigrationContext)?.Suffix ?? string.Empty);
    }

    #region Blob-only operations context & migrations

    private sealed class BlobOpsMigrationDbContext(DbContextOptions<BlobOpsMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedBlobMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string InvoicesContainerName => $"migblobinv{Suffix}";
        public string AuditsContainerName => $"migblobaud{Suffix}";
        public string ReceiptsContainerName => $"migblobrec{Suffix}";

        public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();
        public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();
        public DbSet<BlobReceipt> Receipts => Set<BlobReceipt>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
            modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
            modelBuilder.Entity<BlobReceipt>().ToBlobContainer(ReceiptsContainerName);
        }
    }

    [DbContext(typeof(BlobOpsMigrationDbContext))]
    [StorageMigration("001_CreateContainers")]
    private sealed class BlobOpsMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateBlobContainersForModel();
            migrationBuilder.CreateBlobContainer<BlobReceipt>();
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteBlobContainer<BlobInvoice>();
            migrationBuilder.DeleteBlobContainer<BlobAuditEntry>();
            migrationBuilder.DeleteBlobContainer<BlobReceipt>();
        }
    }

    [DbContext(typeof(BlobOpsMigrationDbContext))]
    [StorageMigration("002_UpdateAndTransform")]
    private sealed class BlobOpsMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.UpdateBlobTags<BlobInvoice>((blob, tags) =>
            {
                if (!blob.Name.Contains("inv-1", StringComparison.Ordinal))
                {
                    return null;
                }

                tags["MigrationState"] = "migrated";
                return tags;
            });

            migrationBuilder.UpdateBlobMetadata<BlobInvoice>((blob, metadata) =>
            {
                if (!blob.Name.Contains("inv-1", StringComparison.Ordinal))
                {
                    return null;
                }

                metadata["schema"] = "v2";
                return metadata;
            });

            migrationBuilder.TransformBlobs<BlobInvoice>(async (blobClient, cancellationToken) =>
            {
                if (!blobClient.Name.Contains("inv-1", StringComparison.Ordinal))
                {
                    return;
                }

                Response<BlobDownloadResult> download = await blobClient.DownloadContentAsync(cancellationToken);
                JsonObject json = JsonNode.Parse(download.Value.Content.ToString())!.AsObject();
                string? currentDescription = json["Description"]?.GetValue<string>() ?? json["description"]?.GetValue<string>();
                if (json.ContainsKey("Description"))
                {
                    json["Description"] = $"{currentDescription}-transformed";
                }
                else
                {
                    json["description"] = $"{currentDescription}-transformed";
                }

                IDictionary<string, string> tags = (await blobClient.GetTagsAsync(cancellationToken: cancellationToken)).Value.Tags;
                BlobUploadOptions uploadOptions = new()
                {
                    HttpHeaders = new BlobHttpHeaders { ContentType = download.Value.Details.ContentType },
                    Metadata = download.Value.Details.Metadata,
                    Tags = tags
                };
                _ = await blobClient.UploadAsync(BinaryData.FromString(json.ToJsonString()), uploadOptions, cancellationToken);
            });
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    [DbContext(typeof(BlobOpsMigrationDbContext))]
    [StorageMigration("003_CopyAndRename")]
    private sealed class BlobOpsMigration003 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            string invoices = migrationBuilder.Model.FindEntityType(typeof(BlobInvoice))!.GetBlobContainerName();
            string audits = migrationBuilder.Model.FindEntityType(typeof(BlobAuditEntry))!.GetBlobContainerName();

            migrationBuilder.CopyBlobContainer(invoices, $"{invoices}copy");
            migrationBuilder.RenameBlobContainer($"{invoices}copy", $"{invoices}ren");

            migrationBuilder.CopyBlobContainer(audits, $"{audits}copy");
            migrationBuilder.RenameBlobContainer($"{audits}copy", $"{audits}ren");
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            string invoices = migrationBuilder.Model.FindEntityType(typeof(BlobInvoice))!.GetBlobContainerName();
            string audits = migrationBuilder.Model.FindEntityType(typeof(BlobAuditEntry))!.GetBlobContainerName();

            migrationBuilder.DeleteBlobContainer($"{invoices}ren");
            migrationBuilder.DeleteBlobContainer($"{audits}ren");
        }
    }

    [DbContext(typeof(BlobOpsMigrationDbContext))]
    [StorageMigration("004_DeleteReceipts")]
    private sealed class BlobOpsMigration004 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteBlobContainer<BlobReceipt>();

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.CreateBlobContainer<BlobReceipt>();
    }

    #endregion

    #region Concurrent blob-only context & migrations

    private sealed class ConcurrentBlobMigrationDbContext(DbContextOptions<ConcurrentBlobMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedBlobMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string InvoicesContainerName => $"migblobconcinv{Suffix}";
        public int FirstMigrationRuns { get; set; }

        public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
    }

    [DbContext(typeof(ConcurrentBlobMigrationDbContext))]
    [StorageMigration("001_Delayed")]
    private sealed class ConcurrentBlobMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateBlobContainer<BlobInvoice>();
            migrationBuilder.Execute(async (migrationContext, cancellationToken) =>
            {
                await Task.Delay(100, cancellationToken);
                ((ConcurrentBlobMigrationDbContext)migrationContext.Context).FirstMigrationRuns++;
            });
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteBlobContainer<BlobInvoice>();
    }

    [DbContext(typeof(ConcurrentBlobMigrationDbContext))]
    [StorageMigration("002_Final")]
    private sealed class ConcurrentBlobMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    #endregion

    #region Blob lock test context

    private sealed class BlobLockDbContext(DbContextOptions<BlobLockDbContext> options, string suffix)
        : DbContext(options), ISuffixedBlobMigrationContext
    {
        public string Suffix { get; } = suffix;
    }

    #endregion

    #region Mixed Table + Blob context & migration

    private sealed class MixedMigrationDbContext(DbContextOptions<MixedMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedBlobMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string RecordsTableName => $"MigMixRec{Suffix}";
        public string InvoicesContainerName => $"migmixinv{Suffix}";
        public string AuditsContainerName => $"migmixaud{Suffix}";

        public DbSet<BlobMixedRecord> Records => Set<BlobMixedRecord>();
        public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();
        public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<BlobMixedRecord>().ToTableStorage(RecordsTableName);
            modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
            modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
        }
    }

    [DbContext(typeof(MixedMigrationDbContext))]
    [StorageMigration("001_CreateAllStores")]
    private sealed class MixedMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTablesForModel();
            migrationBuilder.CreateBlobContainersForModel();
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteTable<BlobMixedRecord>();
            migrationBuilder.DeleteBlobContainer<BlobInvoice>();
            migrationBuilder.DeleteBlobContainer<BlobAuditEntry>();
        }
    }

    #endregion
}
