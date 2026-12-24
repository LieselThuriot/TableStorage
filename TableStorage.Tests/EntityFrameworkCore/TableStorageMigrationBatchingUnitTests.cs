using Azure;
using Azure.Data.Tables;
using TableStorage.EntityFrameworkCore.Migrations.Internal;

#pragma warning disable EF1001 // The internal batcher is the subject under test.

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class TableStorageMigrationBatchingUnitTests
{
    private static TableTransactionAction CreateAction(string partitionKey, string rowKey, object? value = null)
        => new(TableTransactionActionType.UpsertReplace, new TableEntity(partitionKey, rowKey) { ["Value"] = value });

    [Fact]
    public async Task Batcher_LargeEntities_FlushesBeforeSizeLimit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RecordingTableClient table = new();
        PartitionBatcher batcher = new(table, chunkSize: 100);

        for (int i = 0; i < 10; i++)
        {
            await batcher.AddAsync(CreateAction("p", $"{i}", i % 2 == 0 ? new string('a', 900_000) : new byte[600_000]), ct);
        }

        await batcher.FlushAsync(ct);

        Assert.Equal(10, table.Transactions.Sum(transaction => transaction.Count));
        Assert.True(table.Transactions.Count > 1);
        Assert.All(table.Transactions, transaction =>
            Assert.InRange(transaction.Sum(action => PartitionBatcher.EstimateSize(action.Entity)), 1, PartitionBatcher.MaxBatchBytes));
    }

    [Fact]
    public async Task Batcher_ManyPartitions_NeverBuffersMoreThanLimit()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RecordingTableClient table = new();
        PartitionBatcher batcher = new(table, chunkSize: 100);
        const int total = PartitionBatcher.MaxTotalBufferedActions + 500;

        // The first partition has the most actions, so it's flushed first.
        await batcher.AddAsync(CreateAction("p0", "extra"), ct);
        for (int i = 0; i < total; i++)
        {
            await batcher.AddAsync(CreateAction($"p{i}", "r"), ct);
            int buffered = i + 2 - table.Transactions.Sum(transaction => transaction.Count);
            Assert.InRange(buffered, 0, PartitionBatcher.MaxTotalBufferedActions);
        }

        Assert.Equal(["extra", "r"], table.Transactions[0].Select(action => action.Entity.RowKey));

        await batcher.FlushAsync(ct);
        Assert.Equal(total + 1, table.Transactions.Sum(transaction => transaction.Count));
    }

    [Fact]
    public async Task Batcher_RepeatedRowKeyOrFullChunk_StartsNewTransaction()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        RecordingTableClient table = new();
        PartitionBatcher batcher = new(table, chunkSize: 2);

        foreach (string rowKey in (string[])["1", "1", "2", "3"])
        {
            await batcher.AddAsync(CreateAction("p", rowKey), ct);
        }

        await batcher.FlushAsync(ct);

        Assert.Equal([1, 2, 1], table.Transactions.Select(transaction => transaction.Count));
    }

    [Fact]
    public void EstimateSize_CountsEscapedCharacters()
    {
        int plain = PartitionBatcher.EstimateSize(new TableEntity("p", "r") { ["V"] = new string('a', 1000) });
        int escaped = PartitionBatcher.EstimateSize(new TableEntity("p", "r") { ["V"] = new string('é', 1000) });

        Assert.Equal(5000, escaped - plain);
    }

    private sealed class RecordingTableClient : TableClient
    {
        public List<IReadOnlyList<TableTransactionAction>> Transactions { get; } = [];

        public override Task<Response<IReadOnlyList<Response>>> SubmitTransactionAsync(
            IEnumerable<TableTransactionAction> transactionActions,
            CancellationToken cancellationToken = default)
        {
            Transactions.Add([.. transactionActions]);
            return Task.FromResult(Response.FromValue<IReadOnlyList<Response>>([], null!));
        }
    }
}
