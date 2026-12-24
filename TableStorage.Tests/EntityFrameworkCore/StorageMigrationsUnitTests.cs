using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.Tests.Infrastructure;

#pragma warning disable EF1001 // The options extension is the subject under test.

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class StorageMigrationsUnitTests
{
    private const string First = "20260101_First";
    private const string Second = "20260102_Second";
    private const string Third = "20260103_Third";

    private static DbContextOptions<TContext> CreateOptions<TContext>(Action<TableStorageDbContextOptionsBuilder>? configure = null)
        where TContext : DbContext
        => new DbContextOptionsBuilder<TContext>()
            .UseTableStorage(AzuriteFixture.DevelopmentStorageConnectionString, tableStorageOptionsAction: configure)
            .Options;

    private static TableStorageOptionsExtension GetExtension(Action<TableStorageDbContextOptionsBuilder>? configure = null)
        => CreateOptions<OrderedContext>(configure).FindExtension<TableStorageOptionsExtension>()!;

    private static StorageMigrator CreateMigrator(
        DbContext context,
        IStorageMigrationHistoryRepository[] histories,
        params IStorageMigrationOperationExecutor[] executors)
        => new(
            context.GetService<ICurrentDbContext>(),
            context.GetService<IDbContextOptions>(),
            ((IInfrastructure<IServiceProvider>)context).Instance,
            context.GetService<IStorageMigrationsAssembly>(),
            histories,
            executors);

    [Fact]
    public void Discovery_FindsMigrationsOfCurrentContextInIdOrder()
    {
        using OrderedContext context = new(CreateOptions<OrderedContext>());

        Assert.Equal([First, Second, Third], context.Database.GetStorageMigrations());
        Assert.IsType<FirstMigration>(context.GetService<IStorageMigrationsAssembly>().CreateMigration(First));
    }

    [Fact]
    public void Discovery_DuplicateIds_Throws()
    {
        using DuplicateContext context = new(CreateOptions<DuplicateContext>());

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(context.Database.GetStorageMigrations);
        Assert.Contains("'Duplicate'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Discovery_UsesConfiguredMigrationsAssembly()
    {
        Assembly testAssembly = typeof(StorageMigrationsUnitTests).Assembly;

        using DbContext defaultContext = new(CreateOptions<DbContext>());
        using DbContext assemblyContext = new(CreateOptions<DbContext>(builder => builder.MigrationsAssembly(testAssembly)));
        using DbContext assemblyNameContext = new(CreateOptions<DbContext>(builder => builder.MigrationsAssembly(testAssembly.GetName().Name!)));

        Assert.Empty(defaultContext.Database.GetStorageMigrations());
        Assert.Equal(["External"], assemblyContext.Database.GetStorageMigrations());
        Assert.Equal(["External"], assemblyNameContext.Database.GetStorageMigrations());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    [InlineData("a/b")]
    [InlineData("a\\b")]
    [InlineData("a#b")]
    [InlineData("a?b")]
    [InlineData("a\tb")]
    [InlineData(StorageMigration.InitialDatabase)]
    [InlineData("__MigrationLock")]
    public void StorageMigrationAttribute_InvalidId_Throws(string? id)
        => Assert.ThrowsAny<ArgumentException>(() => new StorageMigrationAttribute(id!));

    [Fact]
    public async Task Migrate_AppliesPendingMigrationsInOrderAndIsIdempotent()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        FakeExecutor executor = new();
        StorageMigrator migrator = CreateMigrator(context, [history], executor);

        Assert.Equal([First, Second, Third], await migrator.GetPendingMigrationsAsync(ct));

        await migrator.MigrateAsync(cancellationToken: ct);
        await migrator.MigrateAsync(cancellationToken: ct);

        Assert.Equal(["Up1", "Up2", "Up3"], executor.Executed);
        Assert.Equal([First, Second, Third], await migrator.GetAppliedMigrationsAsync(ct));
        Assert.Empty(await migrator.GetPendingMigrationsAsync(ct));
        Assert.Equal(2, history.LocksAcquired);
        Assert.Equal(2, history.LocksReleased);
        Assert.All(history.Rows, row => Assert.NotEmpty(row.ProductVersion));
    }

    [Fact]
    public async Task Migrate_WithTarget_UpgradesAndRollsBack()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        FakeExecutor executor = new();
        StorageMigrator migrator = CreateMigrator(context, [history], executor);

        await migrator.MigrateAsync(Second, ct);
        Assert.Equal(["Up1", "Up2"], executor.Executed);
        Assert.Equal([First, Second], await migrator.GetAppliedMigrationsAsync(ct));
        Assert.Equal([Third], await migrator.GetPendingMigrationsAsync(ct));

        await migrator.MigrateAsync(cancellationToken: ct);
        executor.Executed.Clear();

        await migrator.MigrateAsync(First, ct);
        Assert.Equal(["Down3", "Down2"], executor.Executed);
        Assert.Equal([First], await migrator.GetAppliedMigrationsAsync(ct));

        await migrator.MigrateAsync(cancellationToken: ct);
        executor.Executed.Clear();

        await migrator.MigrateAsync(StorageMigration.InitialDatabase, ct);
        Assert.Equal(["Down3", "Down2", "Down1"], executor.Executed);
        Assert.Empty(await migrator.GetAppliedMigrationsAsync(ct));
    }

    [Fact]
    public async Task Migrate_UnknownTarget_ThrowsWithoutLocking()
    {
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        StorageMigrator migrator = CreateMigrator(context, [history], new FakeExecutor());

        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync("Unknown", TestContext.Current.CancellationToken));
        Assert.Equal(0, history.LocksAcquired);
    }

    [Fact]
    public async Task Migrate_RollbackOfAppliedMigrationMissingFromAssembly_ThrowsWithoutChanges()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        FakeExecutor executor = new();
        StorageMigrator migrator = CreateMigrator(context, [history], executor);
        await migrator.MigrateAsync(cancellationToken: ct);
        await history.RecordMigrationAsync(new StorageMigrationHistoryRow("20260102_Removed", "1.0", DateTimeOffset.UtcNow), ct);
        executor.Executed.Clear();

        await Assert.ThrowsAsync<InvalidOperationException>(() => migrator.MigrateAsync(First, ct));

        Assert.Empty(executor.Executed);
        Assert.Equal(4, history.Rows.Count);
    }

    [Fact]
    public async Task Migrate_WithoutDown_ThrowsOnRollbackWithoutChanges()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using NoDownContext context = new(CreateOptions<NoDownContext>());
        FakeHistory history = new();
        FakeExecutor executor = new();
        StorageMigrator migrator = CreateMigrator(context, [history], executor);
        await migrator.MigrateAsync(cancellationToken: ct);
        executor.Executed.Clear();

        await Assert.ThrowsAsync<NotSupportedException>(() => migrator.MigrateAsync(StorageMigration.InitialDatabase, ct));

        Assert.Empty(executor.Executed);
        Assert.Equal(["1", "2"], await migrator.GetAppliedMigrationsAsync(ct));
        Assert.Equal(history.LocksAcquired, history.LocksReleased);
    }

    [Fact]
    public async Task Migrate_MissingExecutor_ThrowsAndReleasesLock()
    {
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        StorageMigrator migrator = CreateMigrator(context, [history], new CustomMigrationOperationExecutor());

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => migrator.MigrateAsync(cancellationToken: TestContext.Current.CancellationToken));

        Assert.Contains(nameof(FakeOperation), exception.Message, StringComparison.Ordinal);
        Assert.Empty(history.Rows);
        Assert.Equal(1, history.LocksReleased);
    }

    [Fact]
    public async Task Migrate_FailingMigration_KeepsCompletedHistoryAndReleasesLock()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        StorageMigrator migrator = CreateMigrator(context, [history], new FakeExecutor { FailOn = "Up2" });

        await Assert.ThrowsAsync<FormatException>(() => migrator.MigrateAsync(cancellationToken: ct));

        Assert.Equal([First], await migrator.GetAppliedMigrationsAsync(ct));
        Assert.Equal(1, history.LocksAcquired);
        Assert.Equal(1, history.LocksReleased);
    }

    [Fact]
    public async Task Migrate_LostLock_StopsBeforeWritingHistoryAndNextOperation()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory history = new();
        FakeExecutor executor = new()
        {
            OnExecuted = name =>
            {
                if (name == "Up2")
                {
                    history.LockLost.Cancel();
                }
            }
        };
        StorageMigrator migrator = CreateMigrator(context, [history], executor);

        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => migrator.MigrateAsync(cancellationToken: ct));

        Assert.Equal("Lost", exception.Message);
        Assert.Equal(["Up1", "Up2"], executor.Executed);
        Assert.Equal([First], await migrator.GetAppliedMigrationsAsync(ct));
        Assert.Equal(1, history.LocksReleased);
    }

    [Fact]
    public async Task Migrate_DisabledLock_DoesNotAcquireLock()
    {
        await using OrderedContext context = new(CreateOptions<OrderedContext>(builder => builder.DisableMigrationLock()));
        FakeHistory history = new();

        await CreateMigrator(context, [history], new FakeExecutor()).MigrateAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(0, history.LocksAcquired);
        Assert.Equal(3, history.Rows.Count);
    }

    [Fact]
    public async Task Migrate_UsesAvailableHistoryRepositoryWithHighestPriority()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        FakeHistory low = new() { Priority = 1 };
        FakeHistory high = new() { Priority = 2 };
        FakeHistory unavailable = new() { Priority = 3, IsAvailable = false };

        await CreateMigrator(context, [low, high, unavailable], new FakeExecutor()).MigrateAsync(cancellationToken: ct);

        Assert.Empty(low.Rows);
        Assert.Equal(3, high.Rows.Count);
        Assert.Empty(unavailable.Rows);
        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateMigrator(context, [unavailable], new FakeExecutor()).MigrateAsync(cancellationToken: ct));
    }

    [Fact]
    public async Task CustomOperation_RunsAsyncCallback()
    {
        CancellationToken ct = TestContext.Current.CancellationToken;
        await using OrderedContext context = new(CreateOptions<OrderedContext>());
        StorageMigrationContext migrationContext = new(context, ((IInfrastructure<IServiceProvider>)context).Instance);
        CustomMigrationOperationExecutor executor = new();
        List<string> calls = [];

        StorageMigrationBuilder builder = new StorageMigrationBuilder(context.Model)
            .Execute(async (callbackContext, token) =>
            {
                await Task.Yield();
                Assert.Same(context, callbackContext.Context);
                Assert.Equal(ct, token);
                calls.Add("async");
            });

        await executor.ExecuteAsync(builder.Operations[0], migrationContext, ct);

        Assert.Equal(["async"], calls);
        await Assert.ThrowsAsync<FormatException>(() => executor.ExecuteAsync(new CustomMigrationOperation((_, _) => throw new FormatException()), migrationContext, ct));
    }

    [Fact]
    public void Options_HaveExpectedDefaults()
    {
        TableStorageOptionsExtension extension = GetExtension();

        Assert.Null(extension.MigrationsAssembly);
        Assert.Null(extension.MigrationsAssemblyName);
        Assert.Equal("EFMigrationsHistory", extension.MigrationsHistoryTableName);
        Assert.Equal(TimeSpan.FromSeconds(30), extension.MigrationLockTimeout);
        Assert.True(extension.MigrationLockEnabled);
    }

    [Fact]
    public void Options_CustomValuesSurviveLaterConfiguration()
    {
        Assembly assembly = typeof(StorageMigrationsUnitTests).Assembly;
        TableStorageOptionsExtension extension = GetExtension(builder => builder
            .MigrationsAssembly(assembly)
            .MigrationsHistoryTable("CustomHistory")
            .MigrationLockTimeout(TimeSpan.FromMinutes(1))
            .DisableMigrationLock()
            .ConfigureTables(options => options.PageSize = 10));

        Assert.Same(assembly, extension.MigrationsAssembly);
        Assert.Equal("CustomHistory", extension.MigrationsHistoryTableName);
        Assert.Equal(TimeSpan.FromMinutes(1), extension.MigrationLockTimeout);
        Assert.False(extension.MigrationLockEnabled);

        extension = extension.WithMigrationsAssembly("Other");
        Assert.Null(extension.MigrationsAssembly);
        Assert.Equal("Other", extension.MigrationsAssemblyName);

        Dictionary<string, string> debugInfo = [];
        extension.Info.PopulateDebugInfo(debugInfo);
        Assert.Equal("Other", debugInfo["TableStorage:MigrationsAssembly"]);
        Assert.Equal("CustomHistory", debugInfo["TableStorage:MigrationsHistoryTableName"]);
        Assert.Equal("0", debugInfo["TableStorage:MigrationLockEnabled"]);
    }

    [Fact]
    public void Options_InvalidValues_Throw()
    {
        Assert.Throws<ArgumentException>(() => GetExtension(builder => builder.MigrationsHistoryTable("__EFMigrationsHistory")));
        Assert.Throws<ArgumentException>(() => GetExtension(builder => builder.MigrationsHistoryTable("ab")));
        Assert.Throws<ArgumentException>(() => GetExtension(builder => builder.MigrationsAssembly(" ")));
        Assert.Throws<ArgumentOutOfRangeException>(() => GetExtension(builder => builder.MigrationLockTimeout(TimeSpan.FromSeconds(-1))));
    }

    [Fact]
    public void Options_ServiceProviderIdentity_SharesServiceProviderAcrossScopedMigrationOptions()
    {
        DbContextOptionsExtensionInfo defaults = GetExtension().Info;

        Assert.True(defaults.ShouldUseSameServiceProvider(GetExtension().Info));
        Assert.Equal(defaults.GetServiceProviderHashCode(), GetExtension().Info.GetServiceProviderHashCode());

        Action<TableStorageDbContextOptionsBuilder>[] variations =
        [
            builder => builder.MigrationsAssembly(typeof(StorageMigrationsUnitTests).Assembly),
            builder => builder.MigrationsAssembly("Other"),
            builder => builder.MigrationsHistoryTable("CustomHistory"),
            builder => builder.MigrationLockTimeout(TimeSpan.FromMinutes(1)),
            builder => builder.DisableMigrationLock()
        ];

        Assert.All(variations, variation =>
        {
            DbContextOptionsExtensionInfo info = GetExtension(variation).Info;
            Assert.True(defaults.ShouldUseSameServiceProvider(info));
            Assert.Equal(defaults.GetServiceProviderHashCode(), info.GetServiceProviderHashCode());
        });
    }

    private sealed class FakeOperation(string name) : StorageMigrationOperation
    {
        public string Name { get; } = name;
    }

    private sealed class FakeExecutor : IStorageMigrationOperationExecutor
    {
        public List<string> Executed { get; } = [];

        public string? FailOn { get; init; }

        public Action<string>? OnExecuted { get; init; }

        public bool CanExecute(StorageMigrationOperation operation) => operation is FakeOperation;

        public Task ExecuteAsync(StorageMigrationOperation operation, StorageMigrationContext context, CancellationToken cancellationToken = default)
        {
            string name = ((FakeOperation)operation).Name;
            if (name == FailOn)
            {
                throw new FormatException();
            }

            Executed.Add(name);
            OnExecuted?.Invoke(name);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeHistory : IStorageMigrationHistoryRepository
    {
        private bool _created;

        public List<StorageMigrationHistoryRow> Rows { get; } = [];

        public CancellationTokenSource LockLost { get; } = new();

        public int LocksAcquired { get; private set; }

        public int LocksReleased { get; private set; }

        public int Priority { get; init; }

        public bool IsAvailable { get; init; } = true;

        public Task<bool> ExistsAsync(CancellationToken cancellationToken = default) => Task.FromResult(_created);

        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default)
        {
            _created = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<StorageMigrationHistoryRow>> GetAppliedMigrationsAsync(CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<StorageMigrationHistoryRow>>([.. Rows]);

        public Task RecordMigrationAsync(StorageMigrationHistoryRow row, CancellationToken cancellationToken = default)
        {
            Assert.True(_created);
            Rows.Add(row);
            return Task.CompletedTask;
        }

        public Task DeleteMigrationAsync(string migrationId, CancellationToken cancellationToken = default)
        {
            Assert.Equal(1, Rows.RemoveAll(row => row.MigrationId == migrationId));
            return Task.CompletedTask;
        }

        public Task<IAsyncDisposable> AcquireLockAsync(TimeSpan timeout, CancellationToken cancellationToken = default)
        {
            LocksAcquired++;
            return Task.FromResult<IAsyncDisposable>(new FakeLock(this));
        }

        private sealed class FakeLock(FakeHistory history) : IStorageMigrationLock
        {
            public CancellationToken LockLostToken => history.LockLost.Token;

            public void ThrowIfLost()
            {
                if (LockLostToken.IsCancellationRequested)
                {
                    throw new InvalidOperationException("Lost");
                }
            }

            public ValueTask DisposeAsync()
            {
                history.LocksReleased++;
                return ValueTask.CompletedTask;
            }
        }
    }

    private sealed class OrderedContext(DbContextOptions<OrderedContext> options) : DbContext(options);

    private sealed class DuplicateContext(DbContextOptions<DuplicateContext> options) : DbContext(options);

    private sealed class NoDownContext(DbContextOptions<NoDownContext> options) : DbContext(options);

    [DbContext(typeof(OrderedContext))]
    [StorageMigration(Third)]
    private sealed class ThirdMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Up3"));

        public override void Down(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Down3"));
    }

    [DbContext(typeof(OrderedContext))]
    [StorageMigration(First)]
    private sealed class FirstMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Up1"));

        public override void Down(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Down1"));
    }

    [DbContext(typeof(OrderedContext))]
    [StorageMigration(Second)]
    private sealed class SecondMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Up2"));

        public override void Down(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Down2"));
    }

    private abstract class EmptyMigration : StorageMigration
    {
        public override void Up(StorageMigrationBuilder migrationBuilder)
        {
        }
    }

    [StorageMigration("20260104_Untargeted")]
    private sealed class UntargetedMigration : EmptyMigration;

    [DbContext(typeof(DuplicateContext))]
    [StorageMigration("Duplicate")]
    private sealed class DuplicateMigration1 : EmptyMigration;

    [DbContext(typeof(DuplicateContext))]
    [StorageMigration("Duplicate")]
    private sealed class DuplicateMigration2 : EmptyMigration;

    [DbContext(typeof(DbContext))]
    [StorageMigration("External")]
    private sealed class ExternalMigration : EmptyMigration;

    [DbContext(typeof(NoDownContext))]
    [StorageMigration("1")]
    private sealed class NoDownMigration : EmptyMigration;

    [DbContext(typeof(NoDownContext))]
    [StorageMigration("2")]
    private sealed class ReversibleMigration : EmptyMigration
    {
        public override void Down(StorageMigrationBuilder migrationBuilder) => migrationBuilder.AddOperation(new FakeOperation("Down2"));
    }
}