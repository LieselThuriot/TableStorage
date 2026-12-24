using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class TableStorageMigrationHistoryRepositoryTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly string _tableName = $"History{Guid.NewGuid():N}";

    private TableClient Table => new(ConnectionString, _tableName);

    private async Task<List<TableEntity>> QueryAllEntitiesAsync(CancellationToken cancellationToken)
    {
        List<TableEntity> entities = [];
        await foreach (TableEntity entity in Table.QueryAsync<TableEntity>(cancellationToken: cancellationToken))
        {
            entities.Add(entity);
        }

        return entities;
    }

    private HistoryContext CreateContext(Action<TableStorageDbContextOptionsBuilder>? configure = null)
        => new(new DbContextOptionsBuilder<HistoryContext>()
            .UseTableStorage(
                ConnectionString,
                options => options.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled,
                builder =>
                {
                    builder.MigrationsHistoryTable(_tableName);
                    configure?.Invoke(builder);
                })
            .Options);

    [Fact]
    public async Task Database_MigratesAndRollsBackEndToEnd()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using HistoryContext context = CreateContext();
        IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();

        Assert.False(await repository.ExistsAsync(ct));
        Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.Equal(["1", "2"], await context.Database.GetPendingStorageMigrationsAsync(ct));

        await context.Database.MigrateStorageAsync(cancellationToken: ct);

        Assert.True(await repository.ExistsAsync(ct));
        Assert.Equal(["1", "2"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
        StorageMigrationHistoryRow row = (await repository.GetAppliedMigrationsAsync(ct))[0];
        Assert.NotEmpty(row.ProductVersion);
        Assert.Equal(DateTimeOffset.UtcNow, row.AppliedAtUtc, TimeSpan.FromMinutes(1));

        await context.Database.MigrateStorageAsync("1", ct);
        Assert.Equal(["1"], await context.Database.GetAppliedStorageMigrationsAsync(ct));

        await context.Database.MigrateStorageAsync(StorageMigration.InitialDatabase, ct);
        Assert.Empty(await QueryAllEntitiesAsync(ct));
    }

    [Fact]
    public async Task Lock_BlocksOthersUntilReleased()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using HistoryContext context = CreateContext();
        IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();

        IAsyncDisposable held = await repository.AcquireLockAsync(TimeSpan.Zero, ct);
        await Assert.ThrowsAsync<TimeoutException>(() => repository.AcquireLockAsync(TimeSpan.FromMilliseconds(300), ct));
        Assert.Empty(await repository.GetAppliedMigrationsAsync(ct));

        Task<IAsyncDisposable> waiting = repository.AcquireLockAsync(TimeSpan.FromSeconds(30), ct);
        await held.DisposeAsync();
        await (await waiting).DisposeAsync();

        Assert.Empty(await QueryAllEntitiesAsync(ct));
    }

    [Fact]
    public async Task Lock_ExpiredLockIsTakenOverAndNotReleasedByStaleHolder()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using HistoryContext context = CreateContext();
        IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();

        IAsyncDisposable stale = await repository.AcquireLockAsync(TimeSpan.Zero, ct);
        TableEntity entity = Assert.Single(await QueryAllEntitiesAsync(ct));
        entity["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddMinutes(-1);
        await Table.UpdateEntityAsync(entity, ETag.All, TableUpdateMode.Replace, ct);

        IAsyncDisposable current = await repository.AcquireLockAsync(TimeSpan.Zero, ct);

        await stale.DisposeAsync();
        TableEntity remaining = Assert.Single(await QueryAllEntitiesAsync(ct));
        Assert.NotEqual(entity.GetString("LockId"), remaining.GetString("LockId"));

        await current.DisposeAsync();
        Assert.Empty(await QueryAllEntitiesAsync(ct));
    }

    [Fact]
    public async Task Lock_Disabled_DoesNotTouchStorage()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using HistoryContext context = CreateContext(builder => builder.DisableMigrationLock());
        IStorageMigrationHistoryRepository repository = context.GetService<IStorageMigrationHistoryRepository>();

        await using IAsyncDisposable first = await repository.AcquireLockAsync(TimeSpan.Zero, ct);
        await using IAsyncDisposable second = await repository.AcquireLockAsync(TimeSpan.Zero, ct);

        Assert.False(await repository.ExistsAsync(ct));
    }

    [Fact]
    public async Task ConcurrentMigrations_ApplyEachMigrationOnce()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        HistoryContext[] contexts = [.. Enumerable.Range(0, 5).Select(_ => CreateContext())];

        await Task.WhenAll(contexts.Select(context => context.Database.MigrateStorageAsync(cancellationToken: ct)));

        Assert.Equal(1, contexts.Sum(context => context.FirstMigrationRuns));
        foreach (HistoryContext context in contexts)
        {
            await context.DisposeAsync();
        }
    }

    public override async ValueTask DisposeAsync()
    {
        await Table.DeleteAsync(CancellationToken.None);
        await base.DisposeAsync();
    }

    private sealed class HistoryContext(DbContextOptions<HistoryContext> options) : DbContext(options)
    {
        public int FirstMigrationRuns { get; set; }
    }

    [DbContext(typeof(HistoryContext))]
    [StorageMigration("1")]
    private sealed class FirstMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.Execute(async (context, cancellationToken) =>
            {
                await Task.Delay(50, cancellationToken);
                ((HistoryContext)context.Context).FirstMigrationRuns++;
            });

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    [DbContext(typeof(HistoryContext))]
    [StorageMigration("2")]
    private sealed class SecondMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }
}