#if !PublishAot
using Azure;
using Azure.Data.Tables;
using TableStorage.Tests.Infrastructure;
using TableStorage.Tests.Models;

namespace TableStorage.Tests.Linq;

public sealed class RuntimeCompilationEdgeCaseTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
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

    private DefaultTableSet<TestModel> CreateSet(string tableName)
    {
        TableOptions options = new();
        TableStorageFactory factory = new(new TableServiceClient(ConnectionString), options.CreateTableIfNotExists);
        return new DefaultTableSet<TestModel>(
            factory,
            tableName,
            options,
            type => new ModelInfo(nameof(TestModel.PrettyPartition), nameof(TestModel.PrettyRow), type));
    }

    [Fact]
    public async Task TakeThenSelect_ProjectsLimitedResults()
    {
        string tableName = NewTableName("rcetake");
        CancellationToken ct = TestContext.Current.CancellationToken;
        DefaultTableSet<TestModel> set = CreateSet(tableName);

        for (int i = 1; i <= 5; i++)
        {
            await set.AddEntityAsync(new TestModel
            {
                PrettyPartition = "p1",
                PrettyRow = $"r{i}",
                MyProperty1 = i * 10,
                MyProperty2 = $"val-{i}"
            }, ct);
        }

        var projected = await set
            .Take(2)
            .Select(x => new { x.PrettyRow, x.MyProperty1 })
            .ToListAsync(ct);

        Assert.Equal(2, projected.Count);
        Assert.All(projected, item =>
        {
            Assert.NotNull(item.PrettyRow);
            Assert.True(item.MyProperty1 >= 10);
        });

        var filteredProjected = await set
            .Where(x => x.MyProperty1 >= 30)
            .Take(1)
            .Select(x => x.MyProperty2)
            .ToListAsync(ct);

        Assert.Single(filteredProjected);
        Assert.StartsWith("val-", filteredProjected[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task TransformedQueryHelper_SingleAsync_And_SingleOrDefaultAsync_HandleZeroOneAndMultipleResults()
    {
        string tableName = NewTableName("rcesingle");
        CancellationToken ct = TestContext.Current.CancellationToken;
        DefaultTableSet<TestModel> set = CreateSet(tableName);

        await set.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 10, MyProperty2 = "only-one" }, ct);
        await set.AddEntityAsync(new TestModel { PrettyPartition = "p2", PrettyRow = "r1", MyProperty1 = 20, MyProperty2 = "dup-1" }, ct);
        await set.AddEntityAsync(new TestModel { PrettyPartition = "p2", PrettyRow = "r2", MyProperty1 = 20, MyProperty2 = "dup-2" }, ct);

        // 0 results
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            set.Where(x => x.MyProperty1 == 999)
                .Select(x => x.MyProperty2)
                .SingleAsync(ct));

        string? none = await set.Where(x => x.MyProperty1 == 999)
            .Select(x => x.MyProperty2)
            .SingleOrDefaultAsync(ct);
        Assert.Null(none);

        // 1 result
        string single = await set.Where(x => x.MyProperty1 == 10)
            .Select(x => x.MyProperty2)
            .SingleAsync(ct);
        Assert.Equal("only-one", single);

        string? singleOrDefault = await set.Where(x => x.MyProperty1 == 10)
            .Select(x => x.MyProperty2)
            .SingleOrDefaultAsync(ct);
        Assert.Equal("only-one", singleOrDefault);

        // >1 results
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            set.Where(x => x.MyProperty1 == 20)
                .Select(x => x.MyProperty2)
                .SingleAsync(ct));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            set.Where(x => x.MyProperty1 == 20)
                .Select(x => x.MyProperty2)
                .SingleOrDefaultAsync(ct));
    }

    [Fact]
    public async Task TableSetExtensions_BatchUpdateAsync_And_BatchUpdateTransactionAsync_UpdateAllEntitiesDirectly()
    {
        string tableName = NewTableName("rcebatch");
        CancellationToken ct = TestContext.Current.CancellationToken;
        DefaultTableSet<TestModel> set = CreateSet(tableName);

        await set.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r1", MyProperty1 = 1, MyProperty2 = "orig" }, ct);
        await set.AddEntityAsync(new TestModel { PrettyPartition = "p1", PrettyRow = "r2", MyProperty1 = 2, MyProperty2 = "orig" }, ct);
        await set.AddEntityAsync(new TestModel { PrettyPartition = "p2", PrettyRow = "r1", MyProperty1 = 3, MyProperty2 = "orig" }, ct);

        int updated = await set.BatchUpdateAsync(x => new TestModel { MyProperty2 = "direct-batch" }, ct);
        Assert.Equal(3, updated);

        List<TestModel> afterBatch = await set.ToListAsync(ct);
        Assert.Equal(3, afterBatch.Count);
        Assert.All(afterBatch, item => Assert.Equal("direct-batch", item.MyProperty2));

        int txUpdated = await set.BatchUpdateTransactionAsync(x => new TestModel { MyProperty2 = "direct-tx" }, ct);
        Assert.Equal(3, txUpdated);

        List<TestModel> afterTx = await set.ToListAsync(ct);
        Assert.Equal(3, afterTx.Count);
        Assert.All(afterTx, item => Assert.Equal("direct-tx", item.MyProperty2));
    }
}
#endif
