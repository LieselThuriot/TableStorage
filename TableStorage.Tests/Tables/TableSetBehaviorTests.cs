using Azure;
using Azure.Data.Tables;
using TableStorage.Tests.Infrastructure;
using TableStorage.Tests.Models;

namespace TableStorage.Tests.Tables;

public sealed class TableSetBehaviorTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly List<string> _tablesToDelete = [];

    private sealed class DerivedTestModel : TestModel;

    public override async ValueTask DisposeAsync()
    {
        TableServiceClient serviceClient = new(ConnectionString);
        foreach (string tableName in _tablesToDelete)
        {
            try
            {
                await serviceClient.DeleteTableAsync(tableName);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Already deleted or never created.
            }
        }

        _tablesToDelete.Clear();
        await base.DisposeAsync();
    }

    private string NewTableName(string prefix)
    {
        string name = $"{prefix}{Guid.NewGuid():N}"[..24];
        _tablesToDelete.Add(name);
        return name;
    }

    private DefaultTableSet<TestModel> CreateSet(string tableName, Action<TableOptions>? configure = null, TableStorageFactory? factory = null)
    {
        TableOptions options = new();
        configure?.Invoke(options);
        TableStorageFactory resolvedFactory = factory ?? new TableStorageFactory(new TableServiceClient(ConnectionString), options.CreateTableIfNotExists);
        return new DefaultTableSet<TestModel>(
            resolvedFactory,
            tableName,
            options,
            type => new ModelInfo(nameof(TestModel.PrettyPartition), nameof(TestModel.PrettyRow), type));
    }

    private static List<TestModel> BuildMultiPartitionEntities()
    {
        List<TestModel> entities = [];
        for (int i = 0; i < 7; i++)
        {
            entities.Add(new TestModel { PrettyPartition = "p1", PrettyRow = $"r{i}", MyProperty1 = i, MyProperty2 = $"p1-{i}" });
        }

        for (int i = 0; i < 5; i++)
        {
            entities.Add(new TestModel { PrettyPartition = "p2", PrettyRow = $"r{i}", MyProperty1 = 100 + i, MyProperty2 = $"p2-{i}" });
        }

        entities.Add(new TestModel { PrettyPartition = "p3", PrettyRow = "r0", MyProperty1 = 200, MyProperty2 = "p3-0" });
        return entities;
    }

    [Fact]
    public async Task SubmitTransactionAsync_WithSafetyEnabled_ChunksMultiPartitionBatch()
    {
        string tableName = NewTableName("tsbchunk");
        DefaultTableSet<TestModel> set = CreateSet(tableName, o =>
        {
            o.TransactionChunkSize = 5;
            o.TransactionSafety = TransactionSafety.Enabled;
        });

        List<TestModel> entities = BuildMultiPartitionEntities();
        List<TableTransactionAction> actions = [.. entities.Select(e => new TableTransactionAction(TableTransactionActionType.Add, e))];

        await set.SubmitTransactionAsync(actions, TestContext.Current.CancellationToken);

        List<TestModel> stored = await set.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(13, stored.Count);
        Assert.Equal(7, stored.Count(x => x.PrettyPartition == "p1"));
        Assert.Equal(5, stored.Count(x => x.PrettyPartition == "p2"));
        Assert.Equal(1, stored.Count(x => x.PrettyPartition == "p3"));
    }

    [Fact]
    public async Task SubmitTransactionWithResponsesAsync_WithSafetyEnabled_ReturnsResponsePerAction()
    {
        string tableName = NewTableName("tsbresp");
        DefaultTableSet<TestModel> set = CreateSet(tableName, o => o.TransactionChunkSize = 5);

        List<TestModel> entities = BuildMultiPartitionEntities();
        List<TableTransactionAction> actions = [.. entities.Select(e => new TableTransactionAction(TableTransactionActionType.Add, e))];

        List<(TableTransactionAction Action, Response Response)> responses =
            await set.SubmitTransactionWithResponsesAsync(actions, TransactionSafety.Enabled, TestContext.Current.CancellationToken);

        Assert.Equal(13, responses.Count);
        Assert.All(responses, item =>
        {
            Assert.False(item.Response.IsError);
            Assert.NotEqual(default, item.Response.Headers.ETag);
        });
    }

    [Fact]
    public void SubmitTransactionWithResponses_Sync_WithSafetyEnabled_ChunksMultiPartitionBatch()
    {
        string tableName = NewTableName("tsbsync");
        DefaultTableSet<TestModel> set = CreateSet(tableName, o => o.TransactionChunkSize = 5);

        List<TestModel> entities = BuildMultiPartitionEntities();
        List<TableTransactionAction> actions = [.. entities.Select(e => new TableTransactionAction(TableTransactionActionType.Add, e))];

        List<(TableTransactionAction Action, Response Response)> responses =
            set.SubmitTransactionWithResponses(actions, TransactionSafety.Enabled);

        Assert.Equal(13, responses.Count);
        Assert.All(responses, item => Assert.False(item.Response.IsError));
    }

    [Fact]
    public async Task SubmitTransactionAsync_WithSafetyDisabled_SucceedsSinglePartitionAndFailsOversizedBatch()
    {
        string tableName = NewTableName("tsbdis");
        DefaultTableSet<TestModel> set = CreateSet(tableName, o => o.TransactionSafety = TransactionSafety.Disabled);

        List<TableTransactionAction> singlePartitionActions =
        [
            new(TableTransactionActionType.Add, new TestModel { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 1 }),
            new(TableTransactionActionType.Add, new TestModel { PrettyPartition = "p1", PrettyRow = "r2", MyProperty1 = 2 }),
        ];

        await set.SubmitTransactionAsync(singlePartitionActions, TransactionSafety.Disabled, TestContext.Current.CancellationToken);
        List<TestModel> stored = await set.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, stored.Count);

        // TransactionSafety.Disabled bypasses chunking and passes all actions directly to TableClient.
        // Passing >100 actions exceeds Azure Table Storage / Azurite's 100-entity transaction limit.
        List<TableTransactionAction> oversizedActions =
        [
            .. Enumerable.Range(0, 101).Select(i => new TableTransactionAction(
                TableTransactionActionType.Add,
                new TestModel { PrettyPartition = "p1", PrettyRow = $"over-{i}", MyProperty1 = i }))
        ];

        await Assert.ThrowsAnyAsync<Exception>(() =>
            set.SubmitTransactionAsync(oversizedActions, TransactionSafety.Disabled, TestContext.Current.CancellationToken));

        await Assert.ThrowsAnyAsync<Exception>(() =>
            set.SubmitTransactionWithResponsesAsync(oversizedActions, TransactionSafety.Disabled, TestContext.Current.CancellationToken));

        List<TestModel> afterFailedOversized = await set.ToListAsync(TestContext.Current.CancellationToken);
        Assert.Equal(2, afterFailedOversized.Count);
    }

    [Fact]
    public async Task SubmitTransaction_WithInvalidSafetyEnum_ThrowsNotSupportedException()
    {
        string tableName = NewTableName("tsbinv");
        DefaultTableSet<TestModel> set = CreateSet(tableName);
        const TransactionSafety invalid = (TransactionSafety)99;
        TableTransactionAction[] actions =
        [
            new(TableTransactionActionType.Add, new TestModel { PrettyPartition = "p1", PrettyRow = "r1" })
        ];

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            set.SubmitTransactionAsync(actions, invalid, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<NotSupportedException>(() =>
            set.SubmitTransactionWithResponsesAsync(actions, invalid, TestContext.Current.CancellationToken));
        Assert.Throws<NotSupportedException>(() =>
            set.SubmitTransactionWithResponses(actions, invalid));
    }

    [Fact]
    public async Task DeleteEntityAsync_RespectsETagPreconditions()
    {
        string tableName = NewTableName("tsbetag");
        DefaultTableSet<TestModel> set = CreateSet(tableName);
        CancellationToken ct = TestContext.Current.CancellationToken;

        TestModel initial = new() { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 1, MyProperty2 = "v1" };
        await set.AddEntityAsync(initial, ct);

        TestModel fetchedV1 = (await set.GetEntityAsync("p1", "r1", ct))!;
        ETag staleETag = fetchedV1.ETag;
        Assert.NotEqual(default, staleETag);

        // Update on server so staleETag is outdated.
        fetchedV1.MyProperty2 = "v2";
        await set.UpdateEntityAsync(fetchedV1, ct);

        TestModel fetchedV2 = (await set.GetEntityAsync("p1", "r1", ct))!;
        Assert.NotEqual(staleETag, fetchedV2.ETag);

        // Stale ETag via (pk, rk, ifMatch) -> 412
        RequestFailedException exByKey = await Assert.ThrowsAsync<RequestFailedException>(() =>
            set.DeleteEntityAsync("p1", "r1", staleETag, ct));
        Assert.Equal(412, exByKey.Status);

        // Stale ETag via entity overload -> 412
        fetchedV1.ETag = staleETag;
        RequestFailedException exByEntity = await Assert.ThrowsAsync<RequestFailedException>(() =>
            set.DeleteEntityAsync(fetchedV1, ct));
        Assert.Equal(412, exByEntity.Status);

        // Matching ETag succeeds
        await set.DeleteEntityAsync(fetchedV2, ct);
        (bool exists, TestModel? afterDelete) = await set.TryGetEntityAsync("p1", "r1", ct);
        Assert.False(exists);
        Assert.Null(afterDelete);
    }

    [Fact]
    public void OfType_OnNonPolymorphicTableSet_ThrowsNotSupportedException()
    {
        string tableName = NewTableName("tsboftype");
        DefaultTableSet<TestModel> set = CreateSet(tableName);

        Assert.Throws<NotSupportedException>(() => set.OfType<DerivedTestModel>());
    }

    [Fact]
    public async Task CreateIfNotExistsMode_Disabled_FailsWith404OnMissingTable()
    {
        string tableName = NewTableName("tsbdis404");
        DefaultTableSet<TestModel> set = CreateSet(tableName, o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled);

        RequestFailedException ex = await Assert.ThrowsAsync<RequestFailedException>(() =>
            set.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r1" }, TestContext.Current.CancellationToken));
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public async Task CreateIfNotExistsMode_Once_CreatesOnlyFirstTime()
    {
        string tableName = NewTableName("tsbonce");
        CancellationToken ct = TestContext.Current.CancellationToken;
        TableServiceClient serviceClient = new(ConnectionString);
        TableStorageFactory sharedFactory = new(serviceClient, CreateIfNotExistsMode.Once);

        DefaultTableSet<TestModel> firstSet = CreateSet(tableName, o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Once, sharedFactory);
        await firstSet.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r1" }, ct);

        // Delete table externally; a second set using the same Once factory will NOT re-create it.
        await serviceClient.DeleteTableAsync(tableName, ct);

        DefaultTableSet<TestModel> secondSet = CreateSet(tableName, o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Once, sharedFactory);
        RequestFailedException ex = await Assert.ThrowsAsync<RequestFailedException>(() =>
            secondSet.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r2" }, ct));
        Assert.Equal(404, ex.Status);
    }

    [Fact]
    public async Task CreateIfNotExistsMode_Always_RecreatesTableAfterExternalDelete()
    {
        string tableName = NewTableName("tsbalways");
        CancellationToken ct = TestContext.Current.CancellationToken;
        TableServiceClient serviceClient = new(ConnectionString);
        TableStorageFactory sharedFactory = new(serviceClient, CreateIfNotExistsMode.Always);

        DefaultTableSet<TestModel> firstSet = CreateSet(tableName, o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Always, sharedFactory);
        await firstSet.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r1" }, ct);

        await serviceClient.DeleteTableAsync(tableName, ct);

        DefaultTableSet<TestModel> secondSet = CreateSet(tableName, o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Always, sharedFactory);
        await secondSet.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r2" }, ct);

        TestModel? reloaded = await secondSet.GetEntityOrDefaultAsync("p1", "r2", ct);
        Assert.NotNull(reloaded);
    }
}
