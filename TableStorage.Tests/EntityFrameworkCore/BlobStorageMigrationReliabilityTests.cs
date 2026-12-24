using System.Text.Json.Nodes;
using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Migrations;
using TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;
using TableStorage.Blobs.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class BlobStorageMigrationReliabilityTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..12];
    private readonly List<string> _containers = [];

    private string HistoryContainer => $"relhist{_suffix}";

    private BlobReliabilityContext CreateContext()
        => new(new DbContextOptionsBuilder<BlobReliabilityContext>()
            .UseBlobStorage(
                ConnectionString,
                options => options.CreateContainerIfNotExists = CreateIfNotExistsMode.Disabled,
                blobStorageOptionsAction: builder => builder.MigrationsHistoryContainer(HistoryContainer))
            .Options);

    private BlobContainerClient GetContainer(string name)
    {
        string containerName = $"{name}{_suffix}";
        _containers.Add(containerName);
        return new BlobContainerClient(ConnectionString, containerName);
    }

    private async Task ExecuteAsync(StorageMigrationOperation operation)
    {
        await using BlobReliabilityContext context = CreateContext();
        BlobStorageMigrationOperationExecutor executor = new(context.GetService<BlobStorageClientProvider>());
        StorageMigrationContext migrationContext = new(context, ((IInfrastructure<IServiceProvider>)context).Instance);

        await executor.ExecuteAsync(operation, migrationContext, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task RenameContainer_PreservesSettingsAndContent_AndCanBeRetried()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobContainerClient source = GetContainer("renold");
        BlobContainerClient target = GetContainer("rennew");
        _ = await source.CreateAsync(PublicAccessType.Blob, new Dictionary<string, string> { ["owner"] = "team" }, cancellationToken: ct);

        // Larger than a single block, so the content is copied in several requests.
        byte[] large = new byte[(9 * 1024 * 1024) + 17];
        new Random(1).NextBytes(large);
        _ = await source.GetBlobClient("large").UploadAsync(
            BinaryData.FromBytes(large),
            new BlobUploadOptions
            {
                HttpHeaders = new BlobHttpHeaders { ContentType = "application/custom", CacheControl = "no-cache" },
                Metadata = new Dictionary<string, string> { ["schema"] = "v1" }
            },
            ct);
        _ = await source.GetBlobClient("empty").UploadAsync(BinaryData.FromBytes([]), ct);

        AppendBlobClient append = source.GetAppendBlobClient("append");
        _ = await append.CreateAsync(cancellationToken: ct);
        for (int offset = 0; offset < large.Length; offset += 4 * 1024 * 1024)
        {
            await using MemoryStream block = new(large, offset, Math.Min(4 * 1024 * 1024, large.Length - offset));
            _ = await append.AppendBlockAsync(block, cancellationToken: ct);
        }

        _ = await source.GetAppendBlobClient("append-empty").CreateAsync(cancellationToken: ct);
        RenameBlobContainerOperation operation = new(source.Name, target.Name);

        await ExecuteAsync(operation);
        await ExecuteAsync(operation);

        Assert.False((await source.ExistsAsync(ct)).Value);
        BlobContainerProperties container = await target.GetPropertiesAsync(cancellationToken: ct);
        Assert.Equal(PublicAccessType.Blob, container.PublicAccess);
        Assert.Equal("team", container.Metadata["owner"]);

        BlobDownloadResult copy = await target.GetBlobClient("large").DownloadContentAsync(ct);
        Assert.True(copy.Content.ToMemory().Span.SequenceEqual(large));
        Assert.Equal("application/custom", copy.Details.ContentType);
        Assert.Equal("no-cache", copy.Details.CacheControl);
        Assert.Equal("v1", copy.Details.Metadata["schema"]);

        BlobDownloadResult appendCopy = await target.GetBlobClient("append").DownloadContentAsync(ct);
        Assert.True(appendCopy.Content.ToMemory().Span.SequenceEqual(large));
        Assert.Equal(BlobType.Append, appendCopy.Details.BlobType);

        Assert.Equal(0, (await target.GetBlobClient("empty").GetPropertiesAsync(cancellationToken: ct)).Value.ContentLength);
        Assert.Equal(0, (await target.GetBlobClient("append-empty").GetPropertiesAsync(cancellationToken: ct)).Value.ContentLength);
    }

    [Fact]
    public async Task RenameContainer_NeitherContainerExists_ThrowsWithoutCreatingTarget()
    {
        BlobContainerClient target = GetContainer("rennone");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteAsync(new RenameBlobContainerOperation($"missing{_suffix}", target.Name)));

        Assert.False((await target.ExistsAsync(TestContext.Current.CancellationToken)).Value);
    }

    [Fact]
    public async Task RenameContainer_WithPageBlob_ThrowsAndKeepsSource()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobContainerClient source = GetContainer("pageold");
        BlobContainerClient target = GetContainer("pagenew");
        _ = await source.CreateAsync(cancellationToken: ct);
        PageBlobClient page = source.GetPageBlobClient("page");
        _ = await page.CreateAsync(512, cancellationToken: ct);

        _ = await Assert.ThrowsAsync<NotSupportedException>(
            () => ExecuteAsync(new RenameBlobContainerOperation(source.Name, target.Name)));

        Assert.True((await page.ExistsAsync(ct)).Value);
    }

    [Fact]
    public async Task Lock_IsRenewedPastItsLifetime()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using BlobReliabilityContext context = CreateContext();
        BlobStorageMigrationHistoryRepository repository = GetRepository(context);
        repository.LockLifetime = TimeSpan.FromSeconds(1.5);

        IStorageMigrationLock held = Assert.IsAssignableFrom<IStorageMigrationLock>(await repository.AcquireLockAsync(TimeSpan.Zero, ct));

        await Task.Delay(TimeSpan.FromSeconds(4), ct);

        held.ThrowIfLost();
        Assert.False(held.LockLostToken.IsCancellationRequested);
        _ = await Assert.ThrowsAsync<TimeoutException>(() => repository.AcquireLockAsync(TimeSpan.Zero, ct));

        await held.DisposeAsync();

        Assert.Empty(await GetBlobNamesAsync(new BlobContainerClient(ConnectionString, HistoryContainer), ct));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Migrate_LockLost_StopsWithoutWritingHistory(bool deleted)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using BlobReliabilityContext context = CreateContext();
        GetRepository(context).LockLifetime = TimeSpan.FromSeconds(1.5);
        BlobContainerClient history = new(ConnectionString, HistoryContainer);

        context.OnMigration = async cancellationToken =>
        {
            BlobClient lockBlob = history.GetBlobClient(Assert.Single(await GetBlobNamesAsync(history, ct)));
            if (deleted)
            {
                _ = await lockBlob.DeleteAsync(cancellationToken: ct);
            }
            else
            {
                JsonObject json = JsonNode.Parse((await lockBlob.DownloadContentAsync(ct)).Value.Content.ToString())!.AsObject();
                json["LockId"] = "other";
                _ = await lockBlob.UploadAsync(BinaryData.FromString(json.ToJsonString()), overwrite: true, ct);
            }

            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        };

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.MigrateStorageAsync(cancellationToken: ct));

        Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.Equal(deleted ? 0 : 1, (await GetBlobNamesAsync(history, ct)).Count);
    }

    [Fact]
    public async Task EnsureDeleted_ClearsHistory_SoMigrationsAreReapplied()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using BlobReliabilityContext context = CreateContext();
        BlobContainerClient history = new(ConnectionString, HistoryContainer);

        await context.Database.MigrateStorageAsync(cancellationToken: ct);
        _ = await context.Database.EnsureDeletedAsync(ct);

        Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.True((await history.ExistsAsync(ct)).Value);

        await context.Database.MigrateStorageAsync(cancellationToken: ct);

        Assert.Equal(["1"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.True((await new BlobContainerClient(ConnectionString, "reliability-invoices").ExistsAsync(ct)).Value);
        _ = await context.Database.EnsureDeletedAsync(ct);
    }

    public override async ValueTask DisposeAsync()
    {
        foreach (string containerName in _containers.Append(HistoryContainer))
        {
            _ = await new BlobContainerClient(ConnectionString, containerName).DeleteIfExistsAsync(cancellationToken: CancellationToken.None);
        }

        await base.DisposeAsync();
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

    private static BlobStorageMigrationHistoryRepository GetRepository(BlobReliabilityContext context)
        => Assert.IsType<BlobStorageMigrationHistoryRepository>(context.GetService<IStorageMigrationHistoryRepository>());

    private sealed class BlobReliabilityContext(DbContextOptions<BlobReliabilityContext> options) : DbContext(options)
    {
        public Func<CancellationToken, Task>? OnMigration { get; set; }

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<BlobInvoice>().ToBlobContainer("reliability-invoices");
    }

    [DbContext(typeof(BlobReliabilityContext))]
    [StorageMigration("1")]
    private sealed class FirstMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder
                .Execute((context, cancellationToken) => ((BlobReliabilityContext)context.Context).OnMigration?.Invoke(cancellationToken) ?? Task.CompletedTask)
                .CreateBlobContainer<BlobInvoice>();
    }
}
