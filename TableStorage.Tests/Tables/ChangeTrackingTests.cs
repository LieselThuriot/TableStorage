using Azure;
using Azure.Data.Tables;
using TableStorage.Tests.Infrastructure;
using TableStorage.Tests.Models;

namespace TableStorage.Tests.Tables;

public sealed class ChangeTrackingTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly List<string> _tablesToDelete = [];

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

    private ChangeTrackingTableSet<Model4> CreateSet(string tableName, Action<TableOptions>? configure = null)
    {
        TableOptions options = new();
        configure?.Invoke(options);
        TableStorageFactory factory = new(new TableServiceClient(ConnectionString), options.CreateTableIfNotExists);
        return new ChangeTrackingTableSet<Model4>(
            factory,
            tableName,
            options,
            type => new ModelInfo(nameof(Model4.PrettyPartition), nameof(Model4.PrettyRow), type));
    }

    [Fact]
    public async Task UpdateEntityAsync_WithChangesOnly_DefaultsToMergeAndPreservesOutOfBandServerChange()
    {
        string tableName = NewTableName("ctupd");
        CancellationToken ct = TestContext.Current.CancellationToken;
        ChangeTrackingTableSet<Model4> set = CreateSet(tableName, o => o.ChangesOnly = true);

        await set.AddEntityAsync(new Model4
        {
            PrettyPartition = "p1",
            PrettyRow = "r1",
            MyProperty1 = 10,
            MyProperty2 = "initial",
            MyNullableProperty2 = "keep-me"
        }, ct);

        Model4 loaded = (await set.GetEntityAsync("p1", "r1", ct))!;
        Assert.False(loaded.IsChanged());

        // Simulate an out-of-band server modification to MyProperty2.
        TableClient rawClient = new(ConnectionString, tableName);
        TableEntity serverPatch = new("p1", "r1") { ["MyProperty2"] = "server-updated" };
        await rawClient.UpdateEntityAsync(serverPatch, ETag.All, TableUpdateMode.Merge, ct);

        // Client only modifies MyProperty1.
        loaded.MyProperty1 = 42;
        Assert.True(loaded.IsChanged(nameof(Model4.MyProperty1)));
        Assert.False(loaded.IsChanged(nameof(Model4.MyProperty2)));

        await set.UpdateEntityAsync(loaded, ETag.All, mode: null, ct);

        Model4 reloaded = (await set.GetEntityAsync("p1", "r1", ct))!;
        Assert.Equal(42, reloaded.MyProperty1);
        Assert.Equal("server-updated", reloaded.MyProperty2);
        Assert.Equal("keep-me", reloaded.MyNullableProperty2);
    }

    [Fact]
    public async Task UpsertEntityAsync_WithChangesOnly_DefaultsToMergeAndExplicitReplaceOverwrites()
    {
        string tableName = NewTableName("ctups");
        CancellationToken ct = TestContext.Current.CancellationToken;
        ChangeTrackingTableSet<Model4> set = CreateSet(tableName, o => o.ChangesOnly = true);

        await set.AddEntityAsync(new Model4
        {
            PrettyPartition = "p1",
            PrettyRow = "r1",
            MyProperty1 = 1,
            MyProperty2 = "original",
            MyNullableProperty2 = "extra"
        }, ct);

        Model4 loaded = (await set.GetEntityAsync("p1", "r1", ct))!;

        // Out-of-band server edit to MyProperty2.
        TableClient rawClient = new(ConnectionString, tableName);
        await rawClient.UpdateEntityAsync(new TableEntity("p1", "r1") { ["MyProperty2"] = "out-of-band" }, ETag.All, TableUpdateMode.Merge, ct);

        // Default UpsertEntityAsync (mode: null) merges only MyProperty1.
        loaded.MyProperty1 = 99;
        await set.UpsertEntityAsync(loaded, ct);

        Model4 afterMerge = (await set.GetEntityAsync("p1", "r1", ct))!;
        Assert.Equal(99, afterMerge.MyProperty1);
        Assert.Equal("out-of-band", afterMerge.MyProperty2);
        Assert.Equal("extra", afterMerge.MyNullableProperty2);

        // Explicit TableUpdateMode.Replace overwrites the whole entity with only changed fields.
        afterMerge.MyProperty1 = 123;
        await set.UpsertEntityAsync(afterMerge, TableUpdateMode.Replace, ct);

        Model4 afterReplace = (await set.GetEntityAsync("p1", "r1", ct))!;
        Assert.Equal(123, afterReplace.MyProperty1);
        Assert.Null(afterReplace.MyProperty2);
        Assert.Null(afterReplace.MyNullableProperty2);
    }

    [Fact]
    public async Task AcceptChanges_Lifecycle_AcrossReadsAndTransactions()
    {
        string tableName = NewTableName("ctacc");
        CancellationToken ct = TestContext.Current.CancellationToken;
        ChangeTrackingTableSet<Model4> set = CreateSet(tableName, o => o.ChangesOnly = true);

        await set.AddEntityAsync(new Model4 { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 1, MyProperty2 = "a" }, ct);
        await set.AddEntityAsync(new Model4 { PrettyPartition = "p1", PrettyRow = "r2", MyProperty1 = 2, MyProperty2 = "b" }, ct);

        // GetEntityAsync
        Model4? byGet = await set.GetEntityAsync("p1", "r1", ct);
        Assert.NotNull(byGet);
        Assert.False(byGet.IsChanged());

        // TryGetEntityAsync
        (bool found, Model4? byTryGet) = await set.TryGetEntityAsync("p1", "r2", ct);
        Assert.True(found);
        Assert.NotNull(byTryGet);
        Assert.False(byTryGet.IsChanged());

        // QueryAsync (string filter)
        List<Model4> fromStringQuery = [];
        await foreach (Model4 item in set.QueryAsync("PartitionKey eq 'p1'", ct))
        {
            Assert.False(item.IsChanged());
            fromStringQuery.Add(item);
        }

        Assert.Equal(2, fromStringQuery.Count);

        // QueryAsync (expression filter)
        List<Model4> fromExprQuery = [];
        await foreach (Model4 item in set.QueryAsync(x => x.PrettyPartition == "p1", ct))
        {
            Assert.False(item.IsChanged());
            fromExprQuery.Add(item);
        }

        Assert.Equal(2, fromExprQuery.Count);

        // SubmitTransactionAsync calls AcceptChanges on IChangeTracking entities
        byGet.MyProperty1 = 11;
        Assert.True(byGet.IsChanged());
        await set.SubmitTransactionAsync([new TableTransactionAction(TableTransactionActionType.UpdateMerge, byGet, ETag.All)], ct);
        Assert.False(byGet.IsChanged());

        // SubmitTransactionWithResponsesAsync calls AcceptChanges
        byTryGet.MyProperty1 = 22;
        Assert.True(byTryGet.IsChanged());
        List<(TableTransactionAction Action, Response Response)> asyncResponses =
            await set.SubmitTransactionWithResponsesAsync(
                [new TableTransactionAction(TableTransactionActionType.UpdateMerge, byTryGet, ETag.All)],
                TransactionSafety.Enabled,
                ct);
        Assert.Single(asyncResponses);
        Assert.False(byTryGet.IsChanged());
    }

    [Fact]
    public void AcceptChanges_Lifecycle_AcrossSyncReadsAndTransactions()
    {
        string tableName = NewTableName("ctaccs");
        ChangeTrackingTableSet<Model4> set = CreateSet(tableName, o => o.ChangesOnly = true);

        set.SubmitTransactionWithResponses(
            [
                new TableTransactionAction(TableTransactionActionType.Add, new Model4 { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 1, MyProperty2 = "a" }),
                new TableTransactionAction(TableTransactionActionType.Add, new Model4 { PrettyPartition = "p1", PrettyRow = "r2", MyProperty1 = 2, MyProperty2 = "b" }),
            ],
            TransactionSafety.Enabled);

        Model4? syncEntity = set.GetEntityOrDefault("p1", "r1", null);
        Assert.NotNull(syncEntity);
        Assert.False(syncEntity.IsChanged());

        List<Model4> syncQueried = [.. set.Query("PartitionKey eq 'p1'", null, null)];
        Assert.Equal(2, syncQueried.Count);
        Assert.All(syncQueried, item => Assert.False(item.IsChanged()));

        syncEntity.MyProperty1 = 33;
        Assert.True(syncEntity.IsChanged());
        List<(TableTransactionAction Action, Response Response)> syncResponses =
            set.SubmitTransactionWithResponses(
                [new TableTransactionAction(TableTransactionActionType.UpdateMerge, syncEntity, ETag.All)],
                TransactionSafety.Enabled);
        Assert.Single(syncResponses);
        Assert.False(syncEntity.IsChanged());
    }

    [Fact]
    public async Task AddEntityAsync_And_BulkUpdateAsync_RespectChangesOnlyMergeSemantics()
    {
        string tableName = NewTableName("ctbulk");
        CancellationToken ct = TestContext.Current.CancellationToken;
        ChangeTrackingTableSet<Model4> set = CreateSet(tableName, o =>
        {
            o.ChangesOnly = true;
            o.BulkOperation = BulkOperation.Replace; // ChangesOnly should still override default to Merge.
        });

        // AddEntityAsync with only MyProperty1 set (MyProperty2 left unset/unchanged)
        Model4 e1 = new() { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 5 };
        Model4 e2 = new() { PrettyPartition = "p1", PrettyRow = "r2", MyProperty1 = 6, MyProperty2 = "init2" };
        await set.AddEntityAsync(e1, ct);
        await set.AddEntityAsync(e2, ct);

        TableClient rawClient = new(ConnectionString, tableName);
        TableEntity rawE1 = (await rawClient.GetEntityAsync<TableEntity>("p1", "r1", cancellationToken: ct)).Value;
        Assert.Equal(5, rawE1.GetInt32(nameof(Model4.MyProperty1)));
        Assert.False(rawE1.ContainsKey(nameof(Model4.MyProperty2)));

        // Load both entities, then modify MyProperty2 out-of-band on the server.
        Model4 loaded1 = (await set.GetEntityAsync("p1", "r1", ct))!;
        Model4 loaded2 = (await set.GetEntityAsync("p1", "r2", ct))!;

        await rawClient.UpdateEntityAsync(new TableEntity("p1", "r1") { ["MyProperty2"] = "server-1" }, ETag.All, TableUpdateMode.Merge, ct);
        await rawClient.UpdateEntityAsync(new TableEntity("p1", "r2") { ["MyProperty2"] = "server-2" }, ETag.All, TableUpdateMode.Merge, ct);

        // BulkUpdateAsync with default (null) bulkOperation should default to Merge and preserve server-1 / server-2.
        loaded1.MyProperty1 = 50;
        loaded1.ETag = ETag.All;
        loaded2.MyProperty1 = 60;
        loaded2.ETag = ETag.All;
        await set.BulkUpdateAsync([loaded1, loaded2], ct);

        Model4 reloaded1 = (await set.GetEntityAsync("p1", "r1", ct))!;
        Model4 reloaded2 = (await set.GetEntityAsync("p1", "r2", ct))!;
        Assert.Equal(50, reloaded1.MyProperty1);
        Assert.Equal("server-1", reloaded1.MyProperty2);
        Assert.Equal(60, reloaded2.MyProperty1);
        Assert.Equal("server-2", reloaded2.MyProperty2);
    }
}
