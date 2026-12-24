using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Migrations.Operations;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Tests.Infrastructure;

#pragma warning disable VSTHRD103 // The synchronous API is tested as well.

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class TableStorageMigrationReliabilityTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private readonly string _suffix = Guid.NewGuid().ToString("N")[..12];
    private readonly List<string> _tables = [];

    private string HistoryTable => $"RelHist{_suffix}";

    private ReliabilityContext CreateContext()
        => new(new DbContextOptionsBuilder<ReliabilityContext>()
            .UseTableStorage(
                ConnectionString,
                options => options.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled,
                builder => builder.MigrationsHistoryTable(HistoryTable))
            .Options);

    private TableClient GetTable(string name)
    {
        string tableName = $"{name}{_suffix}";
        _tables.Add(tableName);
        return new TableClient(ConnectionString, tableName);
    }

    private async Task<TableClient> CreateTableAsync(string name, params TableEntity[] entities)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        TableClient table = GetTable(name);
        _ = await table.CreateAsync(ct);
        foreach (TableEntity entity in entities)
        {
            _ = await table.AddEntityAsync(entity, ct);
        }

        return table;
    }

    private async Task ExecuteAsync(StorageMigrationOperation operation)
    {
        await using ReliabilityContext context = CreateContext();
        TableStorageMigrationOperationExecutor executor = new(context.GetService<TableStorageClientProvider>());
        StorageMigrationContext migrationContext = new(context, ((IInfrastructure<IServiceProvider>)context).Instance);

        await executor.ExecuteAsync(operation, migrationContext, TestContext.Current.CancellationToken);
    }

    private static TableEntity CreateEntity(string partitionKey, string rowKey, string name)
        => new(partitionKey, rowKey) { ["Name"] = name };

    private static string[] GetContents(TableClient table)
        => [.. table.Query<TableEntity>(cancellationToken: TestContext.Current.CancellationToken)
            .Select(entity => $"{entity.PartitionKey}/{entity.RowKey}={entity.GetString("Name")}")
            .Order(StringComparer.Ordinal)];

    [Fact]
    public async Task RenameTable_RetriedAfterCompletion_KeepsNewTable()
    {
        TableClient source = await CreateTableAsync("RenOld", CreateEntity("p", "1", "A"));
        TableClient target = GetTable("RenNew");
        RenameTableOperation operation = new(source.Name, target.Name);

        await ExecuteAsync(operation);
        await ExecuteAsync(operation);

        Assert.Equal(["p/1=A"], GetContents(target));
    }

    [Fact]
    public async Task RenameTable_NeitherTableExists_ThrowsWithoutCreatingTarget()
    {
        TableClient target = GetTable("RenNone");

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteAsync(new RenameTableOperation($"RenMissing{_suffix}", target.Name)));

        Assert.Equal(404, Assert.Throws<RequestFailedException>(() => GetContents(target)).Status);
    }

    [Fact]
    public async Task Transform_ConcurrentWrite_IsPreserved()
    {
        TableClient table = await CreateTableAsync("ConcWrite", CreateEntity("p", "1", "A"), CreateEntity("p", "2", "B"));
        int calls = 0;

        await ExecuteAsync(
            new TransformEntitiesOperation(table.Name, entity =>
            {
                if (calls++ == 0)
                {
                    TableEntity patch = new(entity.PartitionKey, entity.RowKey) { ["AppValue"] = "written by app" };
                    _ = table.UpdateEntity(patch, ETag.All, TableUpdateMode.Merge, CancellationToken.None);
                }

                entity["Name"] = $"{entity.GetString("Name")}-migrated";
                return entity;
            }));

        Assert.Equal(["p/1=A-migrated", "p/2=B-migrated"], GetContents(table));
        TableEntity changed = await table.GetEntityAsync<TableEntity>("p", "1", cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal("written by app", changed.GetString("AppValue"));
    }

    [Fact]
    public async Task Transform_EntityStopsMatchingFilterOrIsDeleted_IsLeftAlone()
    {
        TableClient table = await CreateTableAsync(
            "ConcFilter",
            CreateEntity("p", "1", "old"),
            CreateEntity("p", "2", "old"),
            CreateEntity("p", "3", "old"));
        int calls = 0;

        await ExecuteAsync(
            new TransformEntitiesOperation(
                table.Name,
                entity =>
                {
                    if (calls++ == 0)
                    {
                        _ = table.UpdateEntity(CreateEntity("p", "1", "app"), ETag.All, TableUpdateMode.Replace, CancellationToken.None);
                        _ = table.DeleteEntity("p", "2", ETag.All, CancellationToken.None);
                    }

                    entity["Name"] = "migrated";
                    return entity;
                },
                "Name eq 'old'"));

        Assert.Equal(["p/1=app", "p/3=migrated"], GetContents(table));
    }

    [Fact]
    public async Task Transform_EntityKeepsChanging_ThrowsConcurrencyException()
    {
        TableClient table = await CreateTableAsync("ConcAlways", CreateEntity("p", "1", "A"));
        int calls = 0;

        _ = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => ExecuteAsync(
            new TransformEntitiesOperation(table.Name, entity =>
            {
                _ = table.UpdateEntity(CreateEntity("p", "1", $"app{++calls}"), ETag.All, TableUpdateMode.Replace, CancellationToken.None);
                entity["Name"] = "migrated";
                return entity;
            })));

        Assert.Equal(4, calls);
        Assert.Equal(["p/1=app4"], GetContents(table));
    }

    [Fact]
    public async Task Transform_ChangedKeys_Throws()
    {
        TableClient table = await CreateTableAsync("ConcKeys", CreateEntity("p", "1", "A"));

        _ = await Assert.ThrowsAsync<InvalidOperationException>(
            () => ExecuteAsync(new TransformEntitiesOperation(table.Name, static entity => CreateEntity("other", entity.RowKey, "B"))));

        Assert.Equal(["p/1=A"], GetContents(table));
    }

    [Fact]
    public async Task Lock_IsRenewedPastItsLifetime()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ReliabilityContext context = CreateContext();
        TableStorageMigrationHistoryRepository repository = GetRepository(context);
        repository.LockLifetime = TimeSpan.FromSeconds(1.5);

        IStorageMigrationLock held = Assert.IsAssignableFrom<IStorageMigrationLock>(await repository.AcquireLockAsync(TimeSpan.Zero, ct));

        await Task.Delay(TimeSpan.FromSeconds(4), ct);

        held.ThrowIfLost();
        Assert.False(held.LockLostToken.IsCancellationRequested);
        _ = await Assert.ThrowsAsync<TimeoutException>(() => repository.AcquireLockAsync(TimeSpan.Zero, ct));

        await held.DisposeAsync();

        Assert.Empty(new TableClient(ConnectionString, HistoryTable).Query<TableEntity>(cancellationToken: ct));
    }

    [Fact]
    public async Task Migrate_LockTakenOver_StopsWithoutWritingHistory()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ReliabilityContext context = CreateContext();
        GetRepository(context).LockLifetime = TimeSpan.FromSeconds(1.5);
        TableClient history = new(ConnectionString, HistoryTable);

        context.OnFirstMigration = async cancellationToken =>
        {
            TableEntity entity = Assert.Single(history.Query<TableEntity>(cancellationToken: ct));
            entity["LockId"] = "other";
            entity["ExpiresAtUtc"] = DateTimeOffset.UtcNow.AddMinutes(5);
            _ = await history.UpdateEntityAsync(entity, ETag.All, TableUpdateMode.Replace, ct);
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
        };

        _ = await Assert.ThrowsAsync<InvalidOperationException>(() => context.Database.MigrateStorageAsync(cancellationToken: ct));

        Assert.False(context.SecondOperationExecuted);
        Assert.Equal("other", Assert.Single(history.Query<TableEntity>(cancellationToken: ct)).GetString("LockId"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EnsureDeleted_ClearsOnlyOwnHistory_SoMigrationsAreReapplied(bool async)
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using ReliabilityContext context = CreateContext();
        TableClient history = new(ConnectionString, HistoryTable);

        await context.Database.MigrateStorageAsync(cancellationToken: ct);
        _ = await history.AddEntityAsync(new TableEntity("OtherContext", "1"), ct);

        _ = async ? await context.Database.EnsureDeletedAsync(ct) : context.Database.EnsureDeleted();

        Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.Equal("OtherContext", Assert.Single(history.Query<TableEntity>(cancellationToken: ct)).PartitionKey);

        await context.Database.MigrateStorageAsync(cancellationToken: ct);

        Assert.Equal(["1"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
        Assert.Empty(await context.Items.ToListAsync(ct));
        _ = await context.Database.EnsureDeletedAsync(ct);
    }

    public override async ValueTask DisposeAsync()
    {
        TableServiceClient serviceClient = new(ConnectionString);
        foreach (string tableName in _tables.Append(HistoryTable))
        {
            _ = await serviceClient.DeleteTableAsync(tableName, CancellationToken.None);
        }

        await base.DisposeAsync();
    }

    private static TableStorageMigrationHistoryRepository GetRepository(ReliabilityContext context)
        => Assert.IsType<TableStorageMigrationHistoryRepository>(context.GetService<IStorageMigrationHistoryRepository>());

    private sealed class ReliabilityContext(DbContextOptions<ReliabilityContext> options) : DbContext(options)
    {
        public Func<CancellationToken, Task>? OnFirstMigration { get; set; }

        public bool SecondOperationExecuted { get; set; }

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<IntegrationItem>().ToTableStorage("ReliabilityItems");
    }

    [DbContext(typeof(ReliabilityContext))]
    [StorageMigration("1")]
    private sealed class FirstMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder
                .Execute((context, cancellationToken) => ((ReliabilityContext)context.Context).OnFirstMigration?.Invoke(cancellationToken) ?? Task.CompletedTask)
                .Execute((context, _) =>
                {
                    ((ReliabilityContext)context.Context).SecondOperationExecuted = true;
                    return Task.CompletedTask;
                })
                .CreateTable<IntegrationItem>();
    }
}
