using System.Reflection;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.Blobs.EntityFrameworkCore.Migrations;
using TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;
using TableStorage.Blobs.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Migrations;
using TableStorage.EntityFrameworkCore.Migrations.Operations;
using TableStorage.Tests.Infrastructure;

#pragma warning disable EF1001 // The options extensions are the subject under test.

namespace TableStorage.Tests.EntityFrameworkCore;

public sealed class BlobStorageMigrationOperationsUnitTests
{
    private static MixedMigrationTestContext CreateMixedContext(Action<BlobStorageDbContextOptionsBuilder>? configureBlobs = null)
    {
        DbContextOptions<MixedMigrationTestContext> options = new DbContextOptionsBuilder<MixedMigrationTestContext>()
            .UseTableStorage(AzuriteFixture.DevelopmentStorageConnectionString)
            .UseBlobStorage(AzuriteFixture.DevelopmentStorageConnectionString, blobStorageOptionsAction: configureBlobs)
            .Options;

        return new MixedMigrationTestContext(options);
    }

    private static BlobOnlyMigrationTestContext CreateBlobOnlyContext(Action<BlobStorageDbContextOptionsBuilder>? configureBlobs = null)
    {
        DbContextOptions<BlobOnlyMigrationTestContext> options = new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
            .UseBlobStorage(AzuriteFixture.DevelopmentStorageConnectionString, blobStorageOptionsAction: configureBlobs)
            .Options;

        return new BlobOnlyMigrationTestContext(options);
    }

    [Fact]
    public void Builder_ContainerLifecycleMethods_RecordExpectedOperations()
    {
        using MixedMigrationTestContext context = CreateMixedContext();
        StorageMigrationBuilder builder = new(context.Model);

        _ = builder
            .CreateBlobContainer("raw-container", PublicAccessType.Blob)
            .CreateBlobContainer<BlobInvoice>(PublicAccessType.BlobContainer)
            .CreateBlobContainer<BlobAuditEntry>()
            .DeleteBlobContainer("old-container")
            .DeleteBlobContainer<BlobAliasedInvoice>()
            .CopyBlobContainer("source-container", "target-container", overwrite: true)
            .RenameBlobContainer("legacy-container", "modern-container");

        Assert.Equal(7, builder.Operations.Count);

        CreateBlobContainerOperation createRaw = Assert.IsType<CreateBlobContainerOperation>(builder.Operations[0]);
        Assert.Equal("raw-container", createRaw.ContainerName);
        Assert.Equal(PublicAccessType.Blob, createRaw.PublicAccessType);

        CreateBlobContainerOperation createTyped = Assert.IsType<CreateBlobContainerOperation>(builder.Operations[1]);
        Assert.Equal("invoices", createTyped.ContainerName);
        Assert.Equal(PublicAccessType.BlobContainer, createTyped.PublicAccessType);

        CreateBlobContainerOperation createAppend = Assert.IsType<CreateBlobContainerOperation>(builder.Operations[2]);
        Assert.Equal("audits", createAppend.ContainerName);
        Assert.Equal(PublicAccessType.None, createAppend.PublicAccessType);

        DeleteBlobContainerOperation deleteRaw = Assert.IsType<DeleteBlobContainerOperation>(builder.Operations[3]);
        Assert.Equal("old-container", deleteRaw.ContainerName);

        DeleteBlobContainerOperation deleteTyped = Assert.IsType<DeleteBlobContainerOperation>(builder.Operations[4]);
        Assert.Equal("aliased-invoices", deleteTyped.ContainerName);

        CopyBlobContainerOperation copy = Assert.IsType<CopyBlobContainerOperation>(builder.Operations[5]);
        Assert.Equal("source-container", copy.SourceContainerName);
        Assert.Equal("target-container", copy.TargetContainerName);
        Assert.True(copy.Overwrite);

        RenameBlobContainerOperation rename = Assert.IsType<RenameBlobContainerOperation>(builder.Operations[6]);
        Assert.Equal("legacy-container", rename.OldContainerName);
        Assert.Equal("modern-container", rename.NewContainerName);
    }

    [Fact]
    public void Builder_CreateBlobContainersForModel_CreatesDistinctBlobAndAppendBlobContainersInSortedOrderAndIgnoresTableEntities()
    {
        using MixedMigrationTestContext context = CreateMixedContext();
        StorageMigrationBuilder builder = new StorageMigrationBuilder(context.Model)
            .CreateBlobContainersForModel(PublicAccessType.Blob);

        CreateBlobContainerOperation[] operations = [.. builder.Operations.Select(Assert.IsType<CreateBlobContainerOperation>)];
        Assert.Equal(["aliased-invoices", "audits", "invoices"], [.. operations.Select(op => op.ContainerName)]);
        Assert.All(operations, op => Assert.Equal(PublicAccessType.Blob, op.PublicAccessType));
    }

    [Fact]
    public void Builder_DataMethods_RecordExpectedOperationsForUntypedAndTypedOverloads()
    {
        using MixedMigrationTestContext context = CreateMixedContext();
        StorageMigrationBuilder builder = new(context.Model);

        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> tagUpdater = static (_, tags) => tags;
        Func<BlobItem, IDictionary<string, string>, IDictionary<string, string>?> metadataUpdater = static (_, metadata) => metadata;
        Func<BlobClient, CancellationToken, Task> asyncTransform = static (_, _) => Task.CompletedTask;

        _ = builder
            .UpdateBlobTags("raw-tags", tagUpdater, prefix: "p1/")
            .UpdateBlobTags<BlobInvoice>(tagUpdater, prefix: "p2/")
            .UpdateBlobMetadata("raw-meta", metadataUpdater, prefix: "m1/")
            .UpdateBlobMetadata<BlobAuditEntry>(metadataUpdater, prefix: "m2/")
            .TransformBlobs("raw-transform", asyncTransform, prefix: "t1/")
            .TransformBlobs<BlobAliasedInvoice>(asyncTransform, prefix: "t2/");

        Assert.Equal(6, builder.Operations.Count);

        UpdateBlobTagsOperation rawTags = Assert.IsType<UpdateBlobTagsOperation>(builder.Operations[0]);
        Assert.Equal("raw-tags", rawTags.ContainerName);
        Assert.Same(tagUpdater, rawTags.TagUpdater);
        Assert.Equal("p1/", rawTags.Prefix);

        UpdateBlobTagsOperation typedTags = Assert.IsType<UpdateBlobTagsOperation>(builder.Operations[1]);
        Assert.Equal("invoices", typedTags.ContainerName);
        Assert.Same(tagUpdater, typedTags.TagUpdater);
        Assert.Equal("p2/", typedTags.Prefix);

        UpdateBlobMetadataOperation rawMeta = Assert.IsType<UpdateBlobMetadataOperation>(builder.Operations[2]);
        Assert.Equal("raw-meta", rawMeta.ContainerName);
        Assert.Same(metadataUpdater, rawMeta.MetadataUpdater);
        Assert.Equal("m1/", rawMeta.Prefix);

        UpdateBlobMetadataOperation typedMeta = Assert.IsType<UpdateBlobMetadataOperation>(builder.Operations[3]);
        Assert.Equal("audits", typedMeta.ContainerName);
        Assert.Same(metadataUpdater, typedMeta.MetadataUpdater);
        Assert.Equal("m2/", typedMeta.Prefix);

        TransformBlobsOperation rawTransform = Assert.IsType<TransformBlobsOperation>(builder.Operations[4]);
        Assert.Equal("raw-transform", rawTransform.ContainerName);
        Assert.Same(asyncTransform, rawTransform.Transform);
        Assert.Equal("t1/", rawTransform.Prefix);

        TransformBlobsOperation typedTransform = Assert.IsType<TransformBlobsOperation>(builder.Operations[5]);
        Assert.Equal("aliased-invoices", typedTransform.ContainerName);
        Assert.Same(asyncTransform, typedTransform.Transform);
        Assert.Equal("t2/", typedTransform.Prefix);
    }

    [Fact]
    public void Executor_CanExecute_MatchesAllBlobOperationsAndRejectsOthers()
    {
        using MixedMigrationTestContext context = CreateMixedContext();
        BlobStorageMigrationOperationExecutor executor = new(context.GetService<BlobStorageClientProvider>());

        StorageMigrationOperation[] supported =
        [
            new CreateBlobContainerOperation("c1"),
            new DeleteBlobContainerOperation("c1"),
            new CopyBlobContainerOperation("c1", "c2"),
            new RenameBlobContainerOperation("c1", "c2"),
            new UpdateBlobTagsOperation("c1", static (_, tags) => tags),
            new UpdateBlobMetadataOperation("c1", static (_, meta) => meta),
            new TransformBlobsOperation("c1", static (_, _) => Task.CompletedTask)
        ];

        Assert.All(supported, operation => Assert.True(executor.CanExecute(operation)));
        Assert.False(executor.CanExecute(new CreateTableOperation("T1")));
        Assert.False(executor.CanExecute(new CustomMigrationOperation(static (_, _) => Task.CompletedTask)));
        Assert.False(executor.CanExecute(new UnknownOperation()));
    }

    [Fact]
    public void ServiceRegistration_RegistersExecutorAndHistoryRepositoryWithExpectedPriorityAndAvailability()
    {
        using MixedMigrationTestContext mixedContext = CreateMixedContext();
        IEnumerable<IStorageMigrationOperationExecutor> executors = mixedContext.GetService<IEnumerable<IStorageMigrationOperationExecutor>>();
        Assert.Contains(executors, static executor => executor is BlobStorageMigrationOperationExecutor);

        IStorageMigrationHistoryRepository[] mixedHistories = [.. mixedContext.GetService<IEnumerable<IStorageMigrationHistoryRepository>>()];
        BlobStorageMigrationHistoryRepository mixedBlobHistory = Assert.Single(mixedHistories.OfType<BlobStorageMigrationHistoryRepository>());
        TableStorageMigrationHistoryRepository mixedTableHistory = Assert.Single(mixedHistories.OfType<TableStorageMigrationHistoryRepository>());

        Assert.Equal(50, mixedBlobHistory.Priority);
        Assert.True(mixedBlobHistory.IsAvailable);
        Assert.Equal(100, mixedTableHistory.Priority);
        Assert.True(mixedTableHistory.IsAvailable);

        using BlobOnlyMigrationTestContext blobOnlyContext = CreateBlobOnlyContext();
        IStorageMigrationHistoryRepository[] blobOnlyHistories = [.. blobOnlyContext.GetService<IEnumerable<IStorageMigrationHistoryRepository>>()];
        BlobStorageMigrationHistoryRepository blobOnlyHistory = Assert.Single(blobOnlyHistories.OfType<BlobStorageMigrationHistoryRepository>());
        TableStorageMigrationHistoryRepository blobOnlyTableHistory = Assert.Single(blobOnlyHistories.OfType<TableStorageMigrationHistoryRepository>());

        Assert.True(blobOnlyHistory.IsAvailable);
        Assert.False(blobOnlyTableHistory.IsAvailable);
    }

    [Fact]
    public void Validation_InvalidArgumentsUnmappedAndTableEntities_Throw()
    {
        using MixedMigrationTestContext context = CreateMixedContext();
        StorageMigrationBuilder builder = new(context.Model);

        Assert.ThrowsAny<ArgumentException>(() => new CreateBlobContainerOperation(""));
        Assert.ThrowsAny<ArgumentException>(() => new CreateBlobContainerOperation("   "));
        Assert.ThrowsAny<ArgumentException>(() => new DeleteBlobContainerOperation(""));
        Assert.Throws<ArgumentException>(() => new CopyBlobContainerOperation("same", "SAME"));
        Assert.Throws<ArgumentException>(() => new RenameBlobContainerOperation("same", "Same"));
        Assert.Throws<ArgumentNullException>(() => new UpdateBlobTagsOperation("c1", null!));
        Assert.Throws<ArgumentNullException>(() => new UpdateBlobMetadataOperation("c1", null!));
        Assert.Throws<ArgumentNullException>(() => new TransformBlobsOperation("c1", null!));

        InvalidOperationException missingEntityEx = Assert.Throws<InvalidOperationException>(() => builder.CreateBlobContainer<EfPlainPocoEntity>());
        Assert.Contains(nameof(EfPlainPocoEntity), missingEntityEx.Message, StringComparison.Ordinal);

        InvalidOperationException tableEntityEx = Assert.Throws<InvalidOperationException>(() => builder.CreateBlobContainer<EfStandardEntity>());
        Assert.Contains(TableStorageAnnotationNames.TableKind, tableEntityEx.Message, StringComparison.Ordinal);

        Assert.Throws<InvalidOperationException>(() => builder.DeleteBlobContainer<EfStandardEntity>());
        Assert.Throws<InvalidOperationException>(() => builder.UpdateBlobTags<EfStandardEntity>(static (_, tags) => tags));
        Assert.Throws<InvalidOperationException>(() => builder.UpdateBlobMetadata<EfStandardEntity>(static (_, meta) => meta));
        Assert.Throws<InvalidOperationException>(() => builder.TransformBlobs<EfStandardEntity>(static (_, _) => Task.CompletedTask));
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("ef-migrations-history")]
    [InlineData("a1-b2-c3")]
    [InlineData("123")]
    public void OptionsBuilder_MigrationsHistoryContainer_AcceptsValidNames(string containerName)
    {
        DbContextOptions<BlobOnlyMigrationTestContext> options = new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
            .UseBlobStorage(
                AzuriteFixture.DevelopmentStorageConnectionString,
                blobStorageOptionsAction: builder => builder.MigrationsHistoryContainer(containerName))
            .Options;

        BlobStorageOptionsExtension extension = options.FindExtension<BlobStorageOptionsExtension>()!;
        Assert.Equal(containerName, extension.MigrationsHistoryContainerName);
    }

    [Fact]
    public void OptionsBuilder_MigrationsHistoryContainer_AcceptsMaxLength63()
    {
        string maxName = new('a', 63);
        DbContextOptions<BlobOnlyMigrationTestContext> options = new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
            .UseBlobStorage(
                AzuriteFixture.DevelopmentStorageConnectionString,
                blobStorageOptionsAction: builder => builder.MigrationsHistoryContainer(maxName))
            .Options;

        Assert.Equal(maxName, options.FindExtension<BlobStorageOptionsExtension>()!.MigrationsHistoryContainerName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ab")]
    [InlineData("Uppercase")]
    [InlineData("-leading")]
    [InlineData("trailing-")]
    [InlineData("double--hyphen")]
    [InlineData("under_score")]
    [InlineData("has.dot")]
    public void OptionsBuilder_MigrationsHistoryContainer_RejectsInvalidNames(string? containerName)
        => Assert.ThrowsAny<ArgumentException>(() =>
            new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
                .UseBlobStorage(
                    AzuriteFixture.DevelopmentStorageConnectionString,
                    blobStorageOptionsAction: builder => builder.MigrationsHistoryContainer(containerName!)));

    [Fact]
    public void OptionsBuilder_MigrationsHistoryContainer_RejectsLengthOver63()
    {
        string tooLong = new('a', 64);
        Assert.Throws<ArgumentException>(() =>
            new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
                .UseBlobStorage(
                    AzuriteFixture.DevelopmentStorageConnectionString,
                    blobStorageOptionsAction: builder => builder.MigrationsHistoryContainer(tooLong)));
    }

    [Fact]
    public void OptionsBuilder_ConfiguresMigrationsAssemblyLockAndBlobOptions()
    {
        Assembly testAssembly = typeof(BlobStorageMigrationOperationsUnitTests).Assembly;
        bool configureBlobsCalled = false;

        DbContextOptions<BlobOnlyMigrationTestContext> options = new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
            .UseBlobStorage(
                AzuriteFixture.DevelopmentStorageConnectionString,
                blobStorageOptionsAction: builder => builder
                    .ConfigureBlobs(_ => configureBlobsCalled = true)
                    .MigrationsAssembly(testAssembly)
                    .MigrationsHistoryContainer("custom-history")
                    .MigrationLockTimeout(TimeSpan.FromSeconds(12))
                    .DisableMigrationLock())
            .Options;

        BlobStorageOptionsExtension blobExtension = options.FindExtension<BlobStorageOptionsExtension>()!;
        TableStorageOptionsExtension tableExtension = options.FindExtension<TableStorageOptionsExtension>()!;

        _ = blobExtension.CreateBlobOptions();
        Assert.True(configureBlobsCalled);
        Assert.Equal("custom-history", blobExtension.MigrationsHistoryContainerName);
        Assert.Equal(testAssembly, tableExtension.MigrationsAssembly);
        Assert.Null(tableExtension.MigrationsAssemblyName);
        Assert.Equal(TimeSpan.FromSeconds(12), tableExtension.MigrationLockTimeout);
        Assert.False(tableExtension.MigrationLockEnabled);

        DbContextOptions<BlobOnlyMigrationTestContext> byNameOptions = new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
            .UseBlobStorage(
                AzuriteFixture.DevelopmentStorageConnectionString,
                blobStorageOptionsAction: builder => builder.MigrationsAssembly("My.Migrations"))
            .Options;

        TableStorageOptionsExtension byNameTableExtension = byNameOptions.FindExtension<TableStorageOptionsExtension>()!;
        Assert.Equal("My.Migrations", byNameTableExtension.MigrationsAssemblyName);
        Assert.Null(byNameTableExtension.MigrationsAssembly);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new DbContextOptionsBuilder<BlobOnlyMigrationTestContext>()
                .UseBlobStorage(
                    AzuriteFixture.DevelopmentStorageConnectionString,
                    blobStorageOptionsAction: builder => builder.MigrationLockTimeout(TimeSpan.FromSeconds(-1))));
    }

    [Fact]
    public void OptionsExtension_ServiceProviderIdentityAndDebugInfo_ReflectMigrationsHistoryContainerName()
    {
        BlobStorageOptionsExtension defaultExt1 = new();
        BlobStorageOptionsExtension defaultExt2 = new();
        BlobStorageOptionsExtension customExt1 = defaultExt1.WithMigrationsHistoryContainerName("custom-migrations");
        BlobStorageOptionsExtension customExt2 = defaultExt2.WithMigrationsHistoryContainerName("custom-migrations");

        Assert.Equal(BlobStorageOptionsExtension.DefaultMigrationsHistoryContainerName, defaultExt1.MigrationsHistoryContainerName);
        Assert.Equal(defaultExt1.Info.GetServiceProviderHashCode(), defaultExt2.Info.GetServiceProviderHashCode());
        Assert.True(defaultExt1.Info.ShouldUseSameServiceProvider(defaultExt2.Info));

        Assert.Equal(customExt1.Info.GetServiceProviderHashCode(), customExt2.Info.GetServiceProviderHashCode());
        Assert.True(customExt1.Info.ShouldUseSameServiceProvider(customExt2.Info));

        Assert.True(defaultExt1.Info.ShouldUseSameServiceProvider(customExt1.Info));
        Assert.Equal(defaultExt1.Info.GetServiceProviderHashCode(), customExt1.Info.GetServiceProviderHashCode());

        Dictionary<string, string> debugInfo = [];
        customExt1.Info.PopulateDebugInfo(debugInfo);
        Assert.Equal("1", debugInfo["BlobStorage:Provider"]);
        Assert.Equal("custom-migrations", debugInfo["BlobStorage:MigrationsHistoryContainerName"]);
    }

    private sealed class UnknownOperation : StorageMigrationOperation;

    private sealed class MixedMigrationTestContext(DbContextOptions<MixedMigrationTestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            _ = modelBuilder.Entity<EfStandardEntity>().ToTableStorage("OrdersTable");
            _ = modelBuilder.Entity<BlobInvoice>().ToBlobContainer("invoices");
            _ = modelBuilder.Entity<BlobAliasedInvoice>().ToBlobContainer("aliased-invoices");
            _ = modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer("audits");
        }
    }

    private sealed class BlobOnlyMigrationTestContext(DbContextOptions<BlobOnlyMigrationTestContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            _ = modelBuilder.Entity<BlobInvoice>().ToBlobContainer("invoices");
        }
    }
}
