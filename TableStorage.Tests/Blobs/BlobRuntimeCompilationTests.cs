#if !PublishAot
using Azure;
using Azure.Storage.Blobs;
using TableStorage.Tests.EntityFrameworkCore;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.Blobs;

public sealed class BlobRuntimeCompilationTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private static readonly string[] s_invoiceTags = [nameof(BlobInvoice.Category), nameof(BlobInvoice.Region)];
    private readonly List<string> _containersToDelete = [];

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

    private BlobSet<BlobInvoice> CreateBlobSet(string containerName, bool useTags = true)
    {
        BlobOptions options = new()
        {
            Serializer = new RecordingBlobSerializer(),
            CreateContainerIfNotExists = CreateIfNotExistsMode.Once,
            UseTags = useTags,
        };
        options.EnableCompilationAtRuntime();

        BlobStorageFactory factory = new(new BlobServiceClient(ConnectionString), options.CreateContainerIfNotExists);
        return new BlobSet<BlobInvoice>(
            factory,
            containerName,
            options,
            type => new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type),
            s_invoiceTags);
    }

    private AppendBlobSet<BlobInvoice> CreateAppendBlobSet(string containerName, bool useTags = true)
    {
        BlobOptions options = new()
        {
            Serializer = new RecordingBlobSerializer(),
            CreateContainerIfNotExists = CreateIfNotExistsMode.Once,
            UseTags = useTags,
        };
        options.EnableCompilationAtRuntime();

        BlobStorageFactory factory = new(new BlobServiceClient(ConnectionString), options.CreateContainerIfNotExists);
        return new AppendBlobSet<BlobInvoice>(
            factory,
            containerName,
            options,
            type => new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type),
            s_invoiceTags);
    }

    [Fact]
    public async Task BlobSet_BatchUpdateAsync_DirectExtension_UpdatesAllEntities()
    {
        string container = NewContainerName("brcblobupd");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books", Description = "old", Amount = 10 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r2", Category = "games", Description = "old", Amount = 20 }, ct);

        int updated = await set.BatchUpdateAsync(x => new BlobInvoice
        {
            PartitionKey = x.PartitionKey,
            RowKey = x.RowKey,
            Category = x.Category,
            Region = x.Region,
            Description = "updated",
            Amount = x.Amount + 5,
        }, ct);

        Assert.Equal(2, updated);

        List<BlobInvoice> all = [];
        await foreach (BlobInvoice item in set.QueryAsync(ct))
        {
            all.Add(item);
        }

        Assert.Equal(2, all.Count);
        Assert.All(all, item => Assert.Equal("updated", item.Description));
        Assert.Contains(all, item => item.RowKey == "r1" && item.Amount == 15);
        Assert.Contains(all, item => item.RowKey == "r2" && item.Amount == 25);
    }

    [Fact]
    public async Task AppendBlobSet_BatchUpdateAsync_DirectExtension_UpdatesAllEntities()
    {
        string container = NewContainerName("brcappupd");
        CancellationToken ct = TestContext.Current.CancellationToken;
        AppendBlobSet<BlobInvoice> set = CreateAppendBlobSet(container);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "logs", Description = "before", Amount = 1 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r2", Category = "logs", Description = "before", Amount = 2 }, ct);

        int updated = await set.BatchUpdateAsync(x => new BlobInvoice
        {
            PartitionKey = x.PartitionKey,
            RowKey = x.RowKey,
            Category = x.Category,
            Description = "after",
            Amount = x.Amount * 10,
        }, ct);

        Assert.Equal(2, updated);

        List<BlobInvoice> all = [];
        await foreach (BlobInvoice item in set.QueryAsync(ct))
        {
            all.Add(item);
        }

        Assert.Equal(2, all.Count);
        Assert.All(all, item => Assert.Equal("after", item.Description));
        Assert.Contains(all, item => item.RowKey == "r1" && item.Amount == 10);
        Assert.Contains(all, item => item.RowKey == "r2" && item.Amount == 20);
    }

    [Fact]
    public async Task CompiledBlobQueryHandler_WithETagPaths_HandlesTagComplexRuntimeAndTagOnlyFilters()
    {
        string container = NewContainerName("brcetag");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, useTags: true);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books", Region = "eu", Description = "guide", Amount = 10 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r2", Category = "books", Region = "us", Description = "novel", Amount = 30 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r3", Category = "games", Region = "eu", Description = "puzzle", Amount = 25 }, ct);

        // 1. Tag + complex filter (IterateBlobsByTagAndComplexFilterWithETagAsync)
        List<(BlobInvoice Entity, ETag ETag)> tagAndComplexAsync = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.Category == "books" && x.Amount > 15, limit: null, ct))
        {
            tagAndComplexAsync.Add((entity, etag));
        }

        Assert.Single(tagAndComplexAsync);
        Assert.Equal("r2", tagAndComplexAsync[0].Entity.RowKey);
        Assert.NotEqual(default, tagAndComplexAsync[0].ETag);

        // 2. Runtime-only filter (IterateFilteredAtRuntimeWithETagAsync)
        List<(BlobInvoice Entity, ETag ETag)> runtimeOnlyAsync = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.Description == "puzzle", limit: null, ct))
        {
            runtimeOnlyAsync.Add((entity, etag));
        }

        Assert.Single(runtimeOnlyAsync);
        Assert.Equal("r3", runtimeOnlyAsync[0].Entity.RowKey);
        Assert.NotEqual(default, runtimeOnlyAsync[0].ETag);

        // 3. Runtime tag-only filter (OperandError + TagOnlyFilter == true, e.g. != on tag)
        List<(BlobInvoice Entity, ETag ETag)> runtimeTagOnlyAsync = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.Category != "games", limit: null, ct))
        {
            runtimeTagOnlyAsync.Add((entity, etag));
        }

        Assert.Equal(2, runtimeTagOnlyAsync.Count);
        Assert.All(runtimeTagOnlyAsync, item =>
        {
            Assert.Equal("books", item.Entity.Category);
            Assert.NotEqual(default, item.ETag);
        });

        // 4. Runtime tag + non-tag filter (OperandError + TagOnlyFilter == false)
        List<(BlobInvoice Entity, ETag ETag)> runtimeTagMixedAsync = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.Category != "games" && x.Amount < 20, limit: null, ct))
        {
            runtimeTagMixedAsync.Add((entity, etag));
        }

        Assert.Single(runtimeTagMixedAsync);
        Assert.Equal("r1", runtimeTagMixedAsync[0].Entity.RowKey);
    }

    [Fact]
    public void CompiledBlobQueryHandler_SyncWithETagPaths_HandlesTagComplexRuntimeAndTagOnlyFilters()
    {
        string container = NewContainerName("brcetags");
        BlobSet<BlobInvoice> set = CreateBlobSet(container, useTags: true);

        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Category = "books", Region = "eu", Description = "guide", Amount = 10 });
        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p1", RowKey = "r2", Category = "books", Region = "us", Description = "novel", Amount = 30 });
        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p2", RowKey = "r3", Category = "games", Region = "eu", Description = "puzzle", Amount = 25 });

        List<(BlobInvoice Entity, ETag ETag)> tagAndComplexSync =
            [.. set.QueryWithETag(x => x.Category == "books" && x.Amount > 15, limit: null)];
        Assert.Single(tagAndComplexSync);
        Assert.Equal("r2", tagAndComplexSync[0].Entity.RowKey);

        List<(BlobInvoice Entity, ETag ETag)> runtimeOnlySync =
            [.. set.QueryWithETag(x => x.Description == "puzzle", limit: null)];
        Assert.Single(runtimeOnlySync);
        Assert.Equal("r3", runtimeOnlySync[0].Entity.RowKey);

        List<(BlobInvoice Entity, ETag ETag)> runtimeTagOnlySync =
            [.. set.QueryWithETag(x => x.Category != "games", limit: null)];
        Assert.Equal(2, runtimeTagOnlySync.Count);
    }

    [Fact]
    public async Task CompiledBlobQueryHandler_WithUseTagsFalse_UsesPartitionPrefixOptimizationAsync()
    {
        string container = NewContainerName("brcprefix");
        CancellationToken ct = TestContext.Current.CancellationToken;
        BlobSet<BlobInvoice> set = CreateBlobSet(container, useTags: false);

        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Amount = 10 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p1", RowKey = "r2", Amount = 25 }, ct);
        await set.AddEntityAsync(new BlobInvoice { PartitionKey = "p2", RowKey = "r1", Amount = 30 }, ct);

        List<(BlobInvoice Entity, ETag ETag)> asyncResults = [];
        await foreach ((BlobInvoice entity, ETag etag) in set.QueryWithETagAsync(x => x.PartitionKey == "p1" && x.Amount > 15, limit: null, ct))
        {
            asyncResults.Add((entity, etag));
        }

        Assert.Single(asyncResults);
        Assert.Equal("r2", asyncResults[0].Entity.RowKey);
        Assert.NotEqual(default, asyncResults[0].ETag);
    }

    [Fact]
    public void CompiledBlobQueryHandler_WithUseTagsFalse_UsesPartitionPrefixOptimizationSync()
    {
        string container = NewContainerName("brcprefixs");
        BlobSet<BlobInvoice> set = CreateBlobSet(container, useTags: false);

        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p1", RowKey = "r1", Amount = 10 });
        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p1", RowKey = "r2", Amount = 25 });
        set.AddEntityWithETag(new BlobInvoice { PartitionKey = "p2", RowKey = "r1", Amount = 30 });

        List<(BlobInvoice Entity, ETag ETag)> syncResults =
            [.. set.QueryWithETag(x => x.PartitionKey == "p1" && x.Amount > 15, limit: null)];
        Assert.Single(syncResults);
        Assert.Equal("r2", syncResults[0].Entity.RowKey);
    }

    [Fact]
    public async Task CompiledBlobQueryHandler_EnumTagRangeComparison_EvaluatesNumericallyAtRuntime()
    {
        string container = NewContainerName("brcenumrng");
        CancellationToken ct = TestContext.Current.CancellationToken;

        BlobOptions options = new()
        {
            Serializer = new RecordingBlobSerializer(),
            CreateContainerIfNotExists = CreateIfNotExistsMode.Once,
            UseTags = true,
        };
        options.EnableCompilationAtRuntime();

        BlobStorageFactory factory = new(new BlobServiceClient(ConnectionString), options.CreateContainerIfNotExists);
        BlobSet<BlobEnumTagEntity> set = new(
            factory,
            container,
            options,
            type => new ModelInfo(ModelInfo.DefaultPartitionKey, ModelInfo.DefaultRowKey, type),
            [nameof(BlobEnumTagEntity.Status)]);

        await set.AddEntityAsync(new BlobEnumTagEntity { PartitionKey = "p1", RowKey = "r-draft", Status = BlobStatus.Draft }, ct);
        await set.AddEntityAsync(new BlobEnumTagEntity { PartitionKey = "p1", RowKey = "r-active", Status = BlobStatus.Active }, ct);

        List<BlobEnumTagEntity> results = [];
        await foreach (BlobEnumTagEntity entity in set.QueryAsync(x => x.Status > BlobStatus.Draft, ct))
        {
            results.Add(entity);
        }

        Assert.Single(results);
        Assert.Equal("r-active", results[0].RowKey);
        Assert.Equal(BlobStatus.Active, results[0].Status);
    }
}

public sealed class BlobEnumTagEntity : IBlobEntity
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;

    [Tag]
    public BlobStatus Status { get; set; }

    public object this[string key] => key switch
    {
        nameof(Status) => Status,
        _ => string.Empty,
    };
}
#endif
