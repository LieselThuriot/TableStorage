using Azure;
using Azure.Data.Tables;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.Polymorphism;

public sealed class PolymorphicDerivedTableSetTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly List<string> _tablesToDelete = [];

    private sealed class UnregisteredDerivedRecord : PolyBaseRecord;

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

    private PolymorphicTableSet<PolyBaseRecord> CreateIsolatedParentSet()
    {
        // Resolve the generated PolyTableContext to obtain its mapper and infoProvider,
        // then create an isolated PolymorphicTableSet on a unique table name.
        PolyTableContext ctx = Resolve<PolyTableContext>(s =>
            s.AddPolyTableContext(ConnectionString, configure: o => o.CreateTableIfNotExists = CreateIfNotExistsMode.Once));

        PolymorphicTableSet<PolyBaseRecord> template = (PolymorphicTableSet<PolyBaseRecord>)ctx.Records;
        string tableName = $"pdt{Guid.NewGuid():N}"[..24];
        _tablesToDelete.Add(tableName);

        TableOptions options = new() { CreateTableIfNotExists = CreateIfNotExistsMode.Once };
        TableStorageFactory factory = new(new TableServiceClient(ConnectionString), options.CreateTableIfNotExists);
        return new PolymorphicTableSet<PolyBaseRecord>(factory, tableName, options, template.InfoProvider, template.Mapper);
    }

    [Fact]
    public async Task GetEntityAsync_And_TryGetEntityAsync_HandleMatchingWrongDiscriminatorAndMissing()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        PolymorphicTableSet<PolyBaseRecord> parent = CreateIsolatedParentSet();
        PolymorphicDerivedTableSet<PolyBaseRecord, PolyCustomer> customers = new(parent);

        await parent.AddEntityAsync(new PolyCustomer { PartitionKey = "p1", RowKey = "c1", Name = "Alice", Credit = 100, CreatedBy = "seed" }, ct);
        await parent.AddEntityAsync(new PolyOrder { PartitionKey = "p1", RowKey = "o1", Total = 42.5, Items = 3, CreatedBy = "seed" }, ct);

        // Matching derived type
        PolyCustomer? fetched = await customers.GetEntityAsync("p1", "c1", ct);
        Assert.NotNull(fetched);
        Assert.Equal("Alice", fetched.Name);
        Assert.Equal(100, fetched.Credit);

        (bool foundMatch, PolyCustomer? tryFetched) = await customers.TryGetEntityAsync("p1", "c1", ct);
        Assert.True(foundMatch);
        Assert.NotNull(tryFetched);
        Assert.Equal("Alice", tryFetched.Name);

        // Wrong discriminator entity (PolyOrder queried through PolyCustomer derived set)
        await Assert.ThrowsAsync<KeyNotFoundException>(() => customers.GetEntityAsync("p1", "o1", ct));

        (bool foundWrong, PolyCustomer? wrongEntity) = await customers.TryGetEntityAsync("p1", "o1", ct);
        Assert.False(foundWrong);
        Assert.Null(wrongEntity);

        // Missing entity
        await Assert.ThrowsAnyAsync<Exception>(() => customers.GetEntityAsync("p1", "missing", ct));

        (bool foundMissing, PolyCustomer? missingEntity) = await customers.TryGetEntityAsync("p1", "missing", ct);
        Assert.False(foundMissing);
        Assert.Null(missingEntity);

        // Unregistered derived type (_hasDiscriminatorValues == false)
        PolymorphicDerivedTableSet<PolyBaseRecord, UnregisteredDerivedRecord> unregistered = new(parent);
        await Assert.ThrowsAsync<KeyNotFoundException>(() => unregistered.GetEntityAsync("p1", "c1", ct));
        (bool foundUnreg, UnregisteredDerivedRecord? unregEntity) = await unregistered.TryGetEntityAsync("p1", "c1", ct);
        Assert.False(foundUnreg);
        Assert.Null(unregEntity);
    }

    [Fact]
    public void SyncQuery_And_GetEntityOrDefault_ReturnOnlyMatchingDerivedType()
    {
        PolymorphicTableSet<PolyBaseRecord> parent = CreateIsolatedParentSet();
        PolymorphicDerivedTableSet<PolyBaseRecord, PolyCustomer> customers = new(parent);

        parent.SubmitTransactionWithResponses(
            [
                new TableTransactionAction(TableTransactionActionType.Add, parent.Mapper.ToTableEntity(new PolyCustomer { PartitionKey = "p1", RowKey = "c1", Name = "Alice", Credit = 100 }, changesOnly: false)),
                new TableTransactionAction(TableTransactionActionType.Add, parent.Mapper.ToTableEntity(new PolyCustomer { PartitionKey = "p2", RowKey = "c2", Name = "Bob", Credit = 20 }, changesOnly: false)),
                new TableTransactionAction(TableTransactionActionType.Add, parent.Mapper.ToTableEntity(new PolyOrder { PartitionKey = "p1", RowKey = "o1", Total = 50, Items = 2 }, changesOnly: false)),
            ],
            TransactionSafety.Enabled);

        // Sync GetEntityOrDefault
        PolyCustomer? match = customers.GetEntityOrDefault("p1", "c1", null);
        Assert.NotNull(match);
        Assert.Equal("Alice", match.Name);

        Assert.Null(customers.GetEntityOrDefault("p1", "o1", null));
        Assert.Null(customers.GetEntityOrDefault("p1", "missing", null));

        // Sync Query (string filter)
        List<PolyCustomer> allCustomers = [.. customers.Query((string?)null, maxPerPage: null, select: null)];
        Assert.Equal(2, allCustomers.Count);
        Assert.Contains(allCustomers, c => c.Name == "Alice");
        Assert.Contains(allCustomers, c => c.Name == "Bob");

        // Sync Query (expression filter, including multi-partition OR split)
        List<PolyCustomer> highCredit = [.. customers.Query(c => c.Credit >= 50, maxPerPage: null, select: null)];
        Assert.Single(highCredit);
        Assert.Equal("Alice", highCredit[0].Name);

        List<PolyCustomer> splitQuery = [.. customers.Query(c => c.PartitionKey == "p1" || c.PartitionKey == "p2", maxPerPage: null, select: null)];
        Assert.Equal(2, splitQuery.Count);

        // Unregistered derived type sync paths return empty / null
        PolymorphicDerivedTableSet<PolyBaseRecord, UnregisteredDerivedRecord> unregistered = new(parent);
        Assert.Null(unregistered.GetEntityOrDefault("p1", "c1", null));
        Assert.Empty(unregistered.Query((string?)null, maxPerPage: null, select: null));
        Assert.Empty(unregistered.Query(_ => true, maxPerPage: null, select: null));
    }
}
