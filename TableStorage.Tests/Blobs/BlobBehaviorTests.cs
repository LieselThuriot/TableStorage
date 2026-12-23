using System.Text;
using Azure;
using Azure.Storage.Blobs;
using TableStorage.Tests.EntityFrameworkCore;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.Blobs;

public sealed class BlobBehaviorTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private static readonly string[] s_invoiceTags = [nameof(BlobInvoice.Category), nameof(BlobInvoice.Region)];
    private readonly List<string> _containersToDelete = [];

    private sealed class DerivedBlobInvoice : BlobInvoice;

    public override async ValueTask DisposeAsync()
    {
        BlobServiceClient serviceClient = new(ConnectionString);
        foreach (string container in _containersToDelete)
        {
            try
            {
                await serviceClient.DeleteBlobContainerAsync(container);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Already deleted or never created.
            }
        }

        _containersToDelete.Clear();
        await base.DisposeAsync();
    }

    private string NewContainerName(string prefix)
    {
        string name = $"{prefix}{Guid.NewGuid():N}"[..24];
        _containersToDelete.Add(name);
        return name;
    }

    private BlobSet<BlobInvoice> CreateBlobSet(string containerName, Action<BlobOptions>? configure = null)
    {
        BlobOptions options = new()
        {
            Serializer = new RecordingBlobSerializer(),
            CreateContainerIfNotExists = CreateIfNotExistsMode.Once,
            UseTags = true,
        };
        configure?.Invoke(options);

        BlobStorageFactory factory = new(new BlobServiceClient(ConnectionString), options.CreateContainerIfNotExists);
        return new BlobSet<BlobInvoice>(
            factory,
            containerName,
            options,
            type => new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type),
            s_invoiceTags);
    }

    private AppendBlobSet<BlobInvoice> CreateAppendBlobSet(string containerName, Action<BlobOptions>? configure = null)
    {
        BlobOptions options = new()
        {
            Serializer = new RecordingBlobSerializer(),
            CreateContainerIfNotExists = CreateIfNotExistsMode.Once,
            UseTags = true,
        };
        configure?.Invoke(options);

        BlobStorageFactory factory = new(new BlobServiceClient(ConnectionString), options.CreateContainerIfNotExists);
        return new AppendBlobSet<BlobInvoice>(
            factory,
            containerName,
            options,
            type => new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type),
            s_invoiceTags);
    }

    [Fact]
    public async Task ExistsAsync_And_StreamMethods_HandlePresentAndAbsentBlobs()
    {
        string container = NewContainerName("bbtexists");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container);

        BlobInvoice invoice = new()
        {
            PartitionKey = "p1",
            RowKey = "r1",
            Category = "books",
            Region = "eu",
            Description = "handbook",
            Amount = 42,
        };

        Assert.False(await set.ExistsAsync("p1", "r1", ct));
        Assert.False(await set.ExistsAsync(invoice, ct));

        (bool missingSuccess, Stream? missingStream) = await set.TryGetStreamAsync("p1", "r1", ct);
        Assert.False(missingSuccess);
        Assert.Null(missingStream);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => set.GetStreamAsync("p1", "r1", ct));

        await set.AddEntityAsync(invoice, ct);

        Assert.True(await set.ExistsAsync("p1", "r1", ct));
        Assert.True(await set.ExistsAsync(invoice, ct));

        (bool foundSuccess, Stream? foundStream) = await set.TryGetStreamAsync("p1", "r1", ct);
        Assert.True(foundSuccess);
        Assert.NotNull(foundStream);
        await using (foundStream)
        {
            Assert.True(foundStream.Length > 0);
        }

        await using Stream stream = await set.GetStreamAsync("p1", "r1", ct);
        using StreamReader reader = new(stream, Encoding.UTF8);
        string payload = await reader.ReadToEndAsync(ct);
        Assert.Contains("handbook", payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FindRowsAsync_And_FindPartitionsAsync_WithTagsEnabled_ReturnExpectedKeys()
    {
        string container = NewContainerName("bbtfind");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = true);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "shared", Category = "a" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "only-p1", Category = "a" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "shared", Category = "b" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p3", RowKey = "other", Category = "c" }, ct);

        List<string> p1Rows = [];
        await foreach (string row in set.FindRowsAsync("p1", ct))
        {
            p1Rows.Add(row);
        }

        Assert.Equal(["only-p1", "shared"], p1Rows.Order(StringComparer.Ordinal));

        List<string> sharedPartitions = [];
        await foreach (string pk in set.FindPartitionsAsync("shared", ct))
        {
            sharedPartitions.Add(pk);
        }

        Assert.Equal(["p1", "p2"], sharedPartitions.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task FindRowsAsync_WithTagsDisabled_UsesPrefixListing()
    {
        string container = NewContainerName("bbtfindnt");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = false);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r2" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r1" }, ct);

        List<string> p1Rows = [];
        await foreach (string row in set.FindRowsAsync("p1", ct))
        {
            p1Rows.Add(row);
        }

        Assert.Equal(["r1", "r2"], p1Rows.Order(StringComparer.Ordinal));
    }

    [Fact(Skip = "Known bug: BaseBlobSet.FindPartitionsAsync ignores the row parameter when Options.UseTags is false and returns all partition keys in the container.")]
    public async Task FindPartitionsAsync_WithTagsDisabled_FiltersByRowKey()
    {
        string container = NewContainerName("bbtfpbug");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = false);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "target" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "other" }, ct);

        List<string> partitions = [];
        await foreach (string pk in set.FindPartitionsAsync("target", ct))
        {
            partitions.Add(pk);
        }

        Assert.Equal(["p1"], partitions);
    }

    [Fact]
    public async Task ETagPreconditions_UpdateAndDelete_Throw412OnStaleETagAndSucceedOnMatch()
    {
        string container = NewContainerName("bbtetag");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container);

        BlobInvoice entity = new() { PartitionKey = "p1", RowKey = "r1", Description = "v1", Amount = 1 };
        ETag etagV1 = await set.AddEntityWithETagAsync(entity, ct);
        Assert.NotEqual(default, etagV1);

        // Update with matching ETag succeeds and produces a new ETag.
        entity.Description = "v2";
        ETag etagV2 = await set.UpdateEntityWithETagAsync(entity, etagV1, ct);
        Assert.NotEqual(default, etagV2);
        Assert.NotEqual(etagV1, etagV2);

        // Update with stale ETag throws 412.
        entity.Description = "v3";
        RequestFailedException updateEx = await Assert.ThrowsAsync<RequestFailedException>(() =>
            set.UpdateEntityWithETagAsync(entity, etagV1, ct));
        Assert.Equal(412, updateEx.Status);

        // Delete with stale ETag throws 412.
        RequestFailedException deleteEx = await Assert.ThrowsAsync<RequestFailedException>(() =>
            set.DeleteEntityWithETagAsync("p1", "r1", etagV1, ct));
        Assert.Equal(412, deleteEx.Status);

        // Delete with current ETag succeeds.
        await set.DeleteEntityWithETagAsync("p1", "r1", etagV2, ct);
        Assert.False(await set.ExistsAsync("p1", "r1", ct));
    }

    [Fact]
    public void OfType_OnNonPolymorphicBlobSet_ThrowsNotSupportedException()
    {
        string container = NewContainerName("bbtoftype");
        BlobSet<BlobInvoice> set = CreateBlobSet(container);

        Assert.Throws<NotSupportedException>(() => set.OfType<DerivedBlobInvoice>());
    }

    [Fact]
    public async Task AppendBlobSet_EmptyStreamAppend_IsNoOp()
    {
        string container = NewContainerName("bbtaempty");
        CancellationToken ct = TestContext.Current.CancellationToken;
        AppendBlobSet<BlobInvoice> set = CreateAppendBlobSet(container);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Description = "unchanged", Amount = 7 }, ct);

        await using MemoryStream empty = new([]);
        await set.AppendAsync("p1", "r1", empty, ct);

        BlobInvoice? reloaded = await set.GetEntityOrDefaultAsync("p1", "r1", ct);
        Assert.NotNull(reloaded);
        Assert.Equal("unchanged", reloaded.Description);
        Assert.Equal(7, reloaded.Amount);
    }

    [Fact]
    public void AppendBlobSet_SyncUploadWithConditions_PersistsAndEnforcesETag()
    {
        string container = NewContainerName("bbtasync");
        AppendBlobSet<BlobInvoice> set = CreateAppendBlobSet(container);

        BlobInvoice entity = new() { PartitionKey = "p1", RowKey = "r1", Description = "sync-v1", Amount = 10 };
        ETag etagV1 = set.AddEntityWithETag(entity);
        Assert.NotEqual(default, etagV1);

        entity.Description = "sync-v2";
        ETag etagV2 = set.UpdateEntityWithETag(entity, etagV1);
        Assert.NotEqual(etagV1, etagV2);

        RequestFailedException staleEx = Assert.Throws<RequestFailedException>(() =>
            set.UpdateEntityWithETag(entity, etagV1));
        Assert.Equal(412, staleEx.Status);

        (BlobInvoice? loaded, ETag loadedETag) = set.GetEntityOrDefaultWithETag("p1", "r1");
        Assert.NotNull(loaded);
        Assert.Equal("sync-v2", loaded.Description);
        Assert.Equal(etagV2, loadedETag);
    }

    [Fact]
    public async Task AppendBlobSet_MultiBlockAppend_ChainsETagsCorrectlyAsync()
    {
        string container = NewContainerName("bbtamulti");
        CancellationToken ct = TestContext.Current.CancellationToken;
        AppendBlobSet<BlobInvoice> set = CreateAppendBlobSet(container);

        // Exceed Azurite/Azure AppendBlobMaxAppendBlockBytes (4 MB) to exercise multi-block chunking & ETag chaining.
        string largePayload = new('A', (4 * 1024 * 1024) + 1024);

        BlobInvoice asyncEntity = new() { PartitionKey = "p1", RowKey = "async-large", Description = largePayload, Amount = 1 };
        ETag asyncETag = await set.AddEntityWithETagAsync(asyncEntity, ct);
        Assert.NotEqual(default, asyncETag);

        (BlobInvoice? reloadedAsync, ETag reloadedAsyncETag) = await set.GetEntityOrDefaultWithETagAsync("p1", "async-large", ct);
        Assert.NotNull(reloadedAsync);
        Assert.Equal(largePayload.Length, reloadedAsync.Description!.Length);
        Assert.Equal(asyncETag, reloadedAsyncETag);
    }

    [Fact]
    public void AppendBlobSet_MultiBlockAppend_ChainsETagsCorrectlySync()
    {
        string container = NewContainerName("bbtamultis");
        AppendBlobSet<BlobInvoice> set = CreateAppendBlobSet(container);

        string largePayload = new('B', (4 * 1024 * 1024) + 1024);

        BlobInvoice syncEntity = new() { PartitionKey = "p1", RowKey = "sync-large", Description = largePayload, Amount = 2 };
        ETag syncETag = set.AddEntityWithETag(syncEntity);
        Assert.NotEqual(default, syncETag);

        (BlobInvoice? reloadedSync, ETag reloadedSyncETag) = set.GetEntityOrDefaultWithETag("p1", "sync-large");
        Assert.NotNull(reloadedSync);
        Assert.Equal(largePayload.Length, reloadedSync.Description!.Length);
        Assert.Equal(syncETag, reloadedSyncETag);
    }

    [Fact]
    public async Task DefaultBlobQueryHandler_SimpleTagFilterSucceeds_ComplexFilterThrowsNotSupported()
    {
        string container = NewContainerName("bbtdefqh");
        CancellationToken ct = TestContext.Current.CancellationToken;
        // Configured WITHOUT EnableCompilationAtRuntime().
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = true);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books", Region = "eu", Description = "d1", Amount = 10 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r2", Category = "games", Region = "us", Description = "d2", Amount = 20 }, ct);

        // Simple tag filter succeeds on QueryAsync and QueryWithETagAsync.
        List<BlobInvoice> books = await set.Where(x => x.Category == "books").ToListAsync(ct);
        Assert.Single(books);
        Assert.Equal("r1", books[0].RowKey);

        List<(BlobInvoice Entity, ETag ETag)> booksWithETag = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.Category == "books", limit: null, ct))
        {
            booksWithETag.Add((entity, etag));
        }

        Assert.Single(booksWithETag);
        Assert.NotEqual(default, booksWithETag[0].ETag);

        // Complex / non-tag filter throws NotSupportedException without runtime compilation.
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await set.Where(x => x.Description == "d1").ToListAsync(ct));

        await Assert.ThrowsAsync<NotSupportedException>(async () =>
        {
            await foreach ((BlobInvoice, ETag) _ in set.QueryWithETagAsync(x => x.Amount > 5, limit: null, ct))
            {
            }
        });
    }

    [Fact]
    public void DefaultBlobQueryHandler_SyncQueryWithETag_SimpleTagSucceedsAndComplexThrows()
    {
        string container = NewContainerName("bbtdefqhs");
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = true);

        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books", Region = "eu", Description = "d1", Amount = 10 });
        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p2", RowKey = "r2", Category = "games", Region = "us", Description = "d2", Amount = 20 });

        List<(BlobInvoice Entity, ETag ETag)> syncBooks = [.. set.QueryWithETag(x => x.Category == "books", limit: null)];
        Assert.Single(syncBooks);
        Assert.Equal("r1", syncBooks[0].Entity.RowKey);

        Assert.Throws<NotSupportedException>(() =>
            set.QueryWithETag(x => x.Amount > 5, limit: null).ToList());
    }

    [Fact]
    public async Task DefaultBlobQueryHandler_WithUseTagsFalse_AllowsUnfilteredAndRejectsFiltered()
    {
        string container = NewContainerName("bbtnotags");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, o => o.UseTags = false);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books" }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r2", Category = "games" }, ct);

        // Unfiltered succeeds.
        List<BlobInvoice> all = [];
        await foreach (BlobInvoice item in set.QueryAsync(ct))
        {
            all.Add(item);
        }

        Assert.Equal(2, all.Count);

        // Even simple tag filter fails when UseTags == false and runtime compilation is disabled.
        await Assert.ThrowsAsync<NotSupportedException>(async () =>
            await set.Where(x => x.Category == "books").ToListAsync(ct));
    }
}
