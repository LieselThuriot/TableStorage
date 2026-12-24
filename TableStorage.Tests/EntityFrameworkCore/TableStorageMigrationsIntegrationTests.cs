using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class TableStorageMigrationsIntegrationTests(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    private static string NewSuffix() => Guid.NewGuid().ToString("N")[..12];

    private TableServiceClient CreateTableServiceClient() => new(ConnectionString);

    private bool TableExists(string tableName)
        => CreateTableServiceClient().Query(filter: $"TableName eq '{tableName}'").Any();

    private async Task TryDeleteTablesAsync(params string[] tableNames)
    {
        TableServiceClient serviceClient = CreateTableServiceClient();
        foreach (string tableName in tableNames)
        {
            try
            {
                await serviceClient.DeleteTableAsync(tableName, CancellationToken.None);
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Table does not exist.
            }
        }
    }

    private DbContextOptions<TContext> BuildOptions<TContext>(
        string historyTableName,
        Action<TableStorageDbContextOptionsBuilder>? configure = null)
        where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>()
            .UseTableStorage(
                ConnectionString,
                options => options.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled,
                builder =>
                {
                    builder.MigrationsHistoryTable(historyTableName);
                    configure?.Invoke(builder);
                })
            .ReplaceService<IModelCacheKeyFactory, TableMigrationModelCacheKeyFactory>()
            .Options;

    [Fact]
    public async Task Lifecycle_CreateTablesForModel_AllowsCrudWithAutoCreationDisabled()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using LifecycleMigrationDbContext context = new(BuildOptions<LifecycleMigrationDbContext>(historyTable), suffix);

        try
        {
            Assert.Equal(["001_CreateModelTables"], context.Database.GetStorageMigrations());
            Assert.Equal(["001_CreateModelTables"], await context.Database.GetPendingStorageMigrationsAsync(ct));
            Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.False(TableExists(context.ItemsTableName));
            Assert.False(TableExists(context.ConvertedTableName));

            await context.Database.MigrateStorageAsync(cancellationToken: ct);

            Assert.Empty(await context.Database.GetPendingStorageMigrationsAsync(ct));
            Assert.Equal(["001_CreateModelTables"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.True(TableExists(context.ItemsTableName));
            Assert.True(TableExists(context.ConvertedTableName));

            await context.Items.AddAsync(
                new IntegrationItem { PartitionKey = "p1", RowKey = "r1", Name = "Widget", Quantity = 4, IsActive = true },
                ct);
            await context.ConvertedItems.AddAsync(
                new IntegrationConvertedItem { PartitionKey = "c1", RowKey = "r1", Status = IntegrationStatus.Published, Price = 12.50m },
                ct);
            _ = await context.SaveChangesAsync(ct);

            await using LifecycleMigrationDbContext reader = new(BuildOptions<LifecycleMigrationDbContext>(historyTable), suffix);
            IntegrationItem? item = await reader.Items.FindAsync(["p1", "r1"], ct);
            IntegrationConvertedItem? converted = await reader.ConvertedItems.FindAsync(["c1", "r1"], ct);

            Assert.NotNull(item);
            Assert.Equal("Widget", item.Name);
            Assert.Equal(4, item.Quantity);
            Assert.True(item.IsActive);

            Assert.NotNull(converted);
            Assert.Equal(IntegrationStatus.Published, converted.Status);
            Assert.Equal(12.50m, converted.Price);
        }
        finally
        {
            await TryDeleteTablesAsync(context.ItemsTableName, context.ConvertedTableName, historyTable);
        }
    }

    [Fact]
    public async Task PropertyOperations_AddRenameAndRemove_TransformRawAndEfEntities()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using PropertyOpsMigrationDbContext context = new(BuildOptions<PropertyOpsMigrationDbContext>(historyTable), suffix);

        try
        {
            await context.Database.MigrateStorageAsync("001_CreateTables", ct);

            TableClient itemsTable = new(ConnectionString, context.ItemsTableName);
            _ = await itemsTable.AddEntityAsync(
                new TableEntity("p1", "existing")
                {
                    ["Name"] = "KeepMe",
                    ["Quantity"] = 1,
                    ["IsActive"] = true,
                    ["LegacyTag"] = "v1",
                    ["ObsoleteField"] = "remove-me"
                },
                ct);
            _ = await itemsTable.AddEntityAsync(
                new TableEntity("p1", "missing")
                {
                    ["Quantity"] = 2,
                    ["IsActive"] = false,
                    ["LegacyTag"] = "v2",
                    ["ObsoleteField"] = "remove-me-too"
                },
                ct);

            TableClient convertedTable = new(ConnectionString, context.ConvertedTableName);
            _ = await convertedTable.AddEntityAsync(
                new TableEntity("c1", "no-status")
                {
                    ["Price"] = 19.95d
                },
                ct);
            _ = await convertedTable.AddEntityAsync(
                new TableEntity("c1", "has-status")
                {
                    ["Status"] = nameof(IntegrationStatus.Archived),
                    ["Price"] = 5.0d
                },
                ct);

            await context.Database.MigrateStorageAsync("002_AddProperties", ct);

            TableEntity existingAfterAdd = (await itemsTable.GetEntityAsync<TableEntity>("p1", "existing", cancellationToken: ct)).Value;
            TableEntity missingAfterAdd = (await itemsTable.GetEntityAsync<TableEntity>("p1", "missing", cancellationToken: ct)).Value;

            Assert.Equal("KeepMe", existingAfterAdd.GetString("Name"));
            Assert.Equal("DefaultName", missingAfterAdd.GetString("Name"));
            Assert.Equal(99, existingAfterAdd.GetInt32("Quantity"));
            Assert.Equal(99, missingAfterAdd.GetInt32("Quantity"));

            TableEntity noStatusAfterAdd = (await convertedTable.GetEntityAsync<TableEntity>("c1", "no-status", cancellationToken: ct)).Value;
            TableEntity hasStatusAfterAdd = (await convertedTable.GetEntityAsync<TableEntity>("c1", "has-status", cancellationToken: ct)).Value;
            Assert.Equal(nameof(IntegrationStatus.Published), noStatusAfterAdd.GetString("Status"));
            Assert.Equal(nameof(IntegrationStatus.Archived), hasStatusAfterAdd.GetString("Status"));

            await using (PropertyOpsMigrationDbContext efReader = new(BuildOptions<PropertyOpsMigrationDbContext>(historyTable), suffix))
            {
                IntegrationConvertedItem? readBack = await efReader.ConvertedItems.FindAsync(["c1", "no-status"], ct);
                Assert.NotNull(readBack);
                Assert.Equal(IntegrationStatus.Published, readBack.Status);
            }

            await context.Database.MigrateStorageAsync("003_RenameAndRemove", ct);

            TableEntity existingFinal = (await itemsTable.GetEntityAsync<TableEntity>("p1", "existing", cancellationToken: ct)).Value;
            TableEntity missingFinal = (await itemsTable.GetEntityAsync<TableEntity>("p1", "missing", cancellationToken: ct)).Value;

            Assert.False(existingFinal.ContainsKey("LegacyTag"));
            Assert.Equal("v1", existingFinal.GetString("CurrentTag"));
            Assert.False(existingFinal.ContainsKey("ObsoleteField"));

            Assert.False(missingFinal.ContainsKey("LegacyTag"));
            Assert.Equal("v2", missingFinal.GetString("CurrentTag"));
            Assert.False(missingFinal.ContainsKey("ObsoleteField"));
        }
        finally
        {
            await TryDeleteTablesAsync(context.ItemsTableName, context.ConvertedTableName, historyTable);
        }
    }

    [Fact]
    public async Task EntityOperations_SeedTransformAndExecute_UpdateStorageCorrectly()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using EntityOpsMigrationDbContext context = new(BuildOptions<EntityOpsMigrationDbContext>(historyTable), suffix);

        try
        {
            await context.Database.MigrateStorageAsync("001_CreateAndSeed", ct);

            await using (EntityOpsMigrationDbContext reader = new(BuildOptions<EntityOpsMigrationDbContext>(historyTable), suffix))
            {
                IntegrationItem? moved = await reader.Items.FindAsync(["p1", "move"], ct);
                IntegrationItem? swapA = await reader.Items.FindAsync(["swap", "a"], ct);
                IntegrationItem? swapB = await reader.Items.FindAsync(["swap", "b"], ct);
                IntegrationItem? kept = await reader.Items.FindAsync(["keep", "same"], ct);

                Assert.NotNull(moved);
                Assert.Equal("MovedUpserted", moved.Name);
                Assert.Equal(10, moved.Quantity);

                Assert.NotNull(swapA);
                Assert.Equal("Alpha", swapA.Name);
                Assert.Equal(2, swapA.Quantity);

                Assert.NotNull(swapB);
                Assert.Equal("Beta", swapB.Name);
                Assert.Equal(8, swapB.Quantity);

                Assert.NotNull(kept);
                Assert.Equal("Stay", kept.Name);
                Assert.Equal(1, kept.Quantity);
            }

            await context.Database.MigrateStorageAsync("002_TransformAndExecute", ct);

            Assert.Equal(1, context.CustomExecuteCalls);
            TableClient table = new(ConnectionString, context.ItemsTableName);
            TableEntity marker = (await table.GetEntityAsync<TableEntity>("meta", "marker", cancellationToken: ct)).Value;
            Assert.Equal("executed", marker.GetString("Name"));

            await using (EntityOpsMigrationDbContext reader = new(BuildOptions<EntityOpsMigrationDbContext>(historyTable), suffix))
            {
                IntegrationItem? moved = await reader.Items.FindAsync(["p1", "move"], ct);
                IntegrationItem? swapA = await reader.Items.FindAsync(["swap", "a"], ct);
                IntegrationItem? swapB = await reader.Items.FindAsync(["swap", "b"], ct);
                IntegrationItem? kept = await reader.Items.FindAsync(["keep", "same"], ct);

                Assert.NotNull(moved);
                Assert.Equal("MovedUpserted-x2", moved.Name);
                Assert.Equal(20, moved.Quantity);

                Assert.NotNull(swapA);
                Assert.Equal("Alpha", swapA.Name);
                Assert.Equal(2, swapA.Quantity);

                Assert.NotNull(swapB);
                Assert.Equal("Beta-x2", swapB.Name);
                Assert.Equal(16, swapB.Quantity);

                Assert.NotNull(kept);
                Assert.Equal("Stay", kept.Name);
                Assert.Equal(1, kept.Quantity);
            }
        }
        finally
        {
            await TryDeleteTablesAsync(context.ItemsTableName, historyTable);
        }
    }

    [Fact]
    public async Task CopyTableAndRenameTable_PreserveEntitiesAndRemoveOldTable()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using CopyRenameMigrationDbContext context = new(BuildOptions<CopyRenameMigrationDbContext>(historyTable), suffix);
        string sourceTable = context.SourceTableName;
        string copyTable = $"{sourceTable}Copy";
        string renamedTable = $"{sourceTable}Ren";

        try
        {
            await context.Database.MigrateStorageAsync("002_CopyTable", ct);

            Assert.True(TableExists(sourceTable));
            Assert.True(TableExists(copyTable));

            TableClient copyClient = new(ConnectionString, copyTable);
            TableEntity copiedA = (await copyClient.GetEntityAsync<TableEntity>("p1", "r1", cancellationToken: ct)).Value;
            TableEntity copiedB = (await copyClient.GetEntityAsync<TableEntity>("p2", "r2", cancellationToken: ct)).Value;
            Assert.Equal("First", copiedA.GetString("Name"));
            Assert.Equal("Second", copiedB.GetString("Name"));

            await context.Database.MigrateStorageAsync("003_RenameTable", ct);

            Assert.True(TableExists(sourceTable));
            Assert.False(TableExists(copyTable));
            Assert.True(TableExists(renamedTable));

            TableClient renamedClient = new(ConnectionString, renamedTable);
            TableEntity renamedA = (await renamedClient.GetEntityAsync<TableEntity>("p1", "r1", cancellationToken: ct)).Value;
            TableEntity renamedB = (await renamedClient.GetEntityAsync<TableEntity>("p2", "r2", cancellationToken: ct)).Value;
            Assert.Equal("First", renamedA.GetString("Name"));
            Assert.Equal("Second", renamedB.GetString("Name"));
        }
        finally
        {
            await TryDeleteTablesAsync(sourceTable, copyTable, renamedTable, historyTable);
        }
    }

    [Fact]
    public async Task TargetedUpAndDownRollbacks_UpdateStorageStateAndHistory()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using RollbackMigrationDbContext context = new(BuildOptions<RollbackMigrationDbContext>(historyTable), suffix);

        try
        {
            await context.Database.MigrateStorageAsync("002_AddConverted", ct);

            Assert.Equal(["001_AddItems", "002_AddConverted"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.Equal(["003_SeedItem"], await context.Database.GetPendingStorageMigrationsAsync(ct));
            Assert.True(TableExists(context.ItemsTableName));
            Assert.True(TableExists(context.ConvertedTableName));
            Assert.Null(await context.Items.FindAsync(["seed", "1"], ct));

            await context.Database.MigrateStorageAsync(cancellationToken: ct);

            Assert.Equal(["001_AddItems", "002_AddConverted", "003_SeedItem"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.Empty(await context.Database.GetPendingStorageMigrationsAsync(ct));
            Assert.NotNull(await context.Items.FindAsync(["seed", "1"], ct));

            await context.Database.MigrateStorageAsync("001_AddItems", ct);
            context.ChangeTracker.Clear();

            Assert.Equal(["001_AddItems"], await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.True(TableExists(context.ItemsTableName));
            Assert.False(TableExists(context.ConvertedTableName));
            Assert.Null(await context.Items.FindAsync(["seed", "1"], ct));

            await context.Database.MigrateStorageAsync(StorageMigration.InitialDatabase, ct);

            Assert.Empty(await context.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.False(TableExists(context.ItemsTableName));
            Assert.False(TableExists(context.ConvertedTableName));
        }
        finally
        {
            await TryDeleteTablesAsync(context.ItemsTableName, context.ConvertedTableName, historyTable);
        }
    }

    [Fact]
    public async Task ConcurrentMigrateAsync_AppliesMigrationOnceAcrossContexts()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        string suffix = NewSuffix();
        string historyTable = $"MigHist{suffix}";

        await using ConcurrentTableMigrationDbContext context1 = new(BuildOptions<ConcurrentTableMigrationDbContext>(historyTable), suffix);
        await using ConcurrentTableMigrationDbContext context2 = new(BuildOptions<ConcurrentTableMigrationDbContext>(historyTable), suffix);

        try
        {
            await Task.WhenAll(
                context1.Database.MigrateStorageAsync(cancellationToken: ct),
                context2.Database.MigrateStorageAsync(cancellationToken: ct));

            Assert.Equal(1, context1.FirstMigrationRuns + context2.FirstMigrationRuns);
            Assert.Equal(["001_Delayed", "002_Final"], await context1.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.Equal(["001_Delayed", "002_Final"], await context2.Database.GetAppliedStorageMigrationsAsync(ct));
            Assert.True(TableExists(context1.ItemsTableName));
        }
        finally
        {
            await TryDeleteTablesAsync(context1.ItemsTableName, historyTable);
        }
    }

    private interface ISuffixedTableMigrationContext
    {
        public string Suffix { get; }
    }

    private sealed class TableMigrationModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
    {
        public override object Create(DbContext context, bool designTime)
            => (base.Create(context, designTime), (context as ISuffixedTableMigrationContext)?.Suffix ?? string.Empty);
    }

    #region Lifecycle context & migrations

    private sealed class LifecycleMigrationDbContext(DbContextOptions<LifecycleMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string ItemsTableName => $"MigLifeItems{Suffix}";
        public string ConvertedTableName => $"MigLifeConv{Suffix}";

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();
        public DbSet<IntegrationConvertedItem> ConvertedItems => Set<IntegrationConvertedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
            modelBuilder.Entity<IntegrationConvertedItem>(entity =>
            {
                entity.ToTableStorage(ConvertedTableName);
                entity.Property(e => e.Status).HasConversion<string>();
                entity.Property(e => e.Price).HasConversion<double>();
            });
        }
    }

    [DbContext(typeof(LifecycleMigrationDbContext))]
    [StorageMigration("001_CreateModelTables")]
    private sealed class LifecycleMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.CreateTablesForModel();

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteTable<IntegrationItem>();
            migrationBuilder.DeleteTable<IntegrationConvertedItem>();
        }
    }

    #endregion

    #region Property operations context & migrations

    private sealed class PropertyOpsMigrationDbContext(DbContextOptions<PropertyOpsMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string ItemsTableName => $"MigPropItems{Suffix}";
        public string ConvertedTableName => $"MigPropConv{Suffix}";

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();
        public DbSet<IntegrationConvertedItem> ConvertedItems => Set<IntegrationConvertedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
            modelBuilder.Entity<IntegrationConvertedItem>(entity =>
            {
                entity.ToTableStorage(ConvertedTableName);
                entity.Property(e => e.Status).HasConversion<string>();
                entity.Property(e => e.Price).HasConversion<double>();
            });
        }
    }

    [DbContext(typeof(PropertyOpsMigrationDbContext))]
    [StorageMigration("001_CreateTables")]
    private sealed class PropertyOpsMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.CreateTablesForModel();

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.DeleteTable<IntegrationItem>();
            migrationBuilder.DeleteTable<IntegrationConvertedItem>();
        }
    }

    [DbContext(typeof(PropertyOpsMigrationDbContext))]
    [StorageMigration("002_AddProperties")]
    private sealed class PropertyOpsMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddProperty<IntegrationItem, string?>(x => x.Name, "DefaultName", overwriteExisting: false);
            migrationBuilder.AddProperty<IntegrationItem, int>(x => x.Quantity, 99, overwriteExisting: true);
            migrationBuilder.AddProperty<IntegrationConvertedItem, IntegrationStatus>(x => x.Status, IntegrationStatus.Published, overwriteExisting: false);
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    [DbContext(typeof(PropertyOpsMigrationDbContext))]
    [StorageMigration("003_RenameAndRemove")]
    private sealed class PropertyOpsMigration003 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.RenameProperty<IntegrationItem>("LegacyTag", "CurrentTag");
            migrationBuilder.RemoveProperty<IntegrationItem>("ObsoleteField");
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    #endregion

    #region Entity operations context & migrations

    private sealed class EntityOpsMigrationDbContext(DbContextOptions<EntityOpsMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string ItemsTableName => $"MigEntItems{Suffix}";
        public int CustomExecuteCalls { get; set; }

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
    }

    [DbContext(typeof(EntityOpsMigrationDbContext))]
    [StorageMigration("001_CreateAndSeed")]
    private sealed class EntityOpsMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable<IntegrationItem>();
            migrationBuilder.Seed(
                [
                    new IntegrationItem { PartitionKey = "p1", RowKey = "move", Name = "Original", Quantity = 1, IsActive = true },
                    new IntegrationItem { PartitionKey = "swap", RowKey = "a", Name = "Alpha", Quantity = 2, IsActive = true },
                    new IntegrationItem { PartitionKey = "swap", RowKey = "b", Name = "Beta", Quantity = 8, IsActive = false }
                ],
                upsert: false);
            migrationBuilder.Seed(
                [
                    new IntegrationItem { PartitionKey = "p1", RowKey = "move", Name = "MovedUpserted", Quantity = 10, IsActive = true },
                    new IntegrationItem { PartitionKey = "keep", RowKey = "same", Name = "Stay", Quantity = 1, IsActive = true }
                ],
                upsert: true);
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteTable<IntegrationItem>();
    }

    [DbContext(typeof(EntityOpsMigrationDbContext))]
    [StorageMigration("002_TransformAndExecute")]
    private sealed class EntityOpsMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.TransformEntities<IntegrationItem>(entity =>
            {
                int quantity = entity.GetInt32("Quantity") ?? 0;
                if (quantity < 5)
                {
                    return null;
                }

                entity["Quantity"] = quantity * 2;
                entity["Name"] = $"{entity.GetString("Name")}-x2";
                return entity;
            });

            migrationBuilder.Execute(async (migrationContext, cancellationToken) =>
            {
                EntityOpsMigrationDbContext dbContext = (EntityOpsMigrationDbContext)migrationContext.Context;
                dbContext.CustomExecuteCalls++;
                TableServiceClient serviceClient = migrationContext.ServiceProvider
                    .GetRequiredService<TableStorageClientProvider>()
                    .GetRequiredServiceClient();
                TableClient table = serviceClient.GetTableClient(dbContext.ItemsTableName);
                _ = await table.UpsertEntityAsync(
                    new TableEntity("meta", "marker") { ["Name"] = "executed", ["Quantity"] = 0, ["IsActive"] = false },
                    TableUpdateMode.Replace,
                    cancellationToken);
            });
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    #endregion

    #region Copy & Rename table context & migrations

    private sealed class CopyRenameMigrationDbContext(DbContextOptions<CopyRenameMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string SourceTableName => $"MigCopySrc{Suffix}";

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<IntegrationItem>().ToTableStorage(SourceTableName);
    }

    [DbContext(typeof(CopyRenameMigrationDbContext))]
    [StorageMigration("001_CreateAndSeed")]
    private sealed class CopyRenameMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable<IntegrationItem>();
            migrationBuilder.Seed(
                [
                    new IntegrationItem { PartitionKey = "p1", RowKey = "r1", Name = "First", Quantity = 1, IsActive = true },
                    new IntegrationItem { PartitionKey = "p2", RowKey = "r2", Name = "Second", Quantity = 2, IsActive = false }
                ]);
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteTable<IntegrationItem>();
    }

    [DbContext(typeof(CopyRenameMigrationDbContext))]
    [StorageMigration("002_CopyTable")]
    private sealed class CopyRenameMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            string sourceTable = migrationBuilder.Model.FindEntityType(typeof(IntegrationItem))!.GetTableName();
            migrationBuilder.CopyTable(sourceTable, $"{sourceTable}Copy");
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            string sourceTable = migrationBuilder.Model.FindEntityType(typeof(IntegrationItem))!.GetTableName();
            migrationBuilder.DeleteTable($"{sourceTable}Copy");
        }
    }

    [DbContext(typeof(CopyRenameMigrationDbContext))]
    [StorageMigration("003_RenameTable")]
    private sealed class CopyRenameMigration003 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            string sourceTable = migrationBuilder.Model.FindEntityType(typeof(IntegrationItem))!.GetTableName();
            migrationBuilder.RenameTable($"{sourceTable}Copy", $"{sourceTable}Ren");
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
            string sourceTable = migrationBuilder.Model.FindEntityType(typeof(IntegrationItem))!.GetTableName();
            migrationBuilder.RenameTable($"{sourceTable}Ren", $"{sourceTable}Copy");
        }
    }

    #endregion

    #region Rollback context & migrations

    private sealed class RollbackMigrationDbContext(DbContextOptions<RollbackMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string ItemsTableName => $"MigRollItems{Suffix}";
        public string ConvertedTableName => $"MigRollConv{Suffix}";

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();
        public DbSet<IntegrationConvertedItem> ConvertedItems => Set<IntegrationConvertedItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
            modelBuilder.Entity<IntegrationConvertedItem>(entity =>
            {
                entity.ToTableStorage(ConvertedTableName);
                entity.Property(e => e.Status).HasConversion<string>();
                entity.Property(e => e.Price).HasConversion<double>();
            });
        }
    }

    [DbContext(typeof(RollbackMigrationDbContext))]
    [StorageMigration("001_AddItems")]
    private sealed class RollbackMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.CreateTable<IntegrationItem>();

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteTable<IntegrationItem>();
    }

    [DbContext(typeof(RollbackMigrationDbContext))]
    [StorageMigration("002_AddConverted")]
    private sealed class RollbackMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.CreateTable<IntegrationConvertedItem>();

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteTable<IntegrationConvertedItem>();
    }

    [DbContext(typeof(RollbackMigrationDbContext))]
    [StorageMigration("003_SeedItem")]
    private sealed class RollbackMigration003 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.Seed([new IntegrationItem { PartitionKey = "seed", RowKey = "1", Name = "Seeded", Quantity = 7, IsActive = true }]);

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.Execute(async (migrationContext, cancellationToken) =>
            {
                RollbackMigrationDbContext dbContext = (RollbackMigrationDbContext)migrationContext.Context;
                TableServiceClient serviceClient = migrationContext.ServiceProvider
                    .GetRequiredService<TableStorageClientProvider>()
                    .GetRequiredServiceClient();
                _ = await serviceClient.GetTableClient(dbContext.ItemsTableName).DeleteEntityAsync("seed", "1", ETag.All, cancellationToken);
            });
    }

    #endregion

    #region Concurrent migration context & migrations

    private sealed class ConcurrentTableMigrationDbContext(DbContextOptions<ConcurrentTableMigrationDbContext> options, string suffix)
        : DbContext(options), ISuffixedTableMigrationContext
    {
        public string Suffix { get; } = suffix;
        public string ItemsTableName => $"MigConcItems{Suffix}";
        public int FirstMigrationRuns { get; set; }

        public DbSet<IntegrationItem> Items => Set<IntegrationItem>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
            => modelBuilder.Entity<IntegrationItem>().ToTableStorage(ItemsTableName);
    }

    [DbContext(typeof(ConcurrentTableMigrationDbContext))]
    [StorageMigration("001_Delayed")]
    private sealed class ConcurrentTableMigration001 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable<IntegrationItem>();
            migrationBuilder.Execute(async (migrationContext, cancellationToken) =>
            {
                await Task.Delay(100, cancellationToken);
                ((ConcurrentTableMigrationDbContext)migrationContext.Context).FirstMigrationRuns++;
            });
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
            => migrationBuilder.DeleteTable<IntegrationItem>();
    }

    [DbContext(typeof(ConcurrentTableMigrationDbContext))]
    [StorageMigration("002_Final")]
    private sealed class ConcurrentTableMigration002 : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
        }

        public override void Down(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    #endregion
}
