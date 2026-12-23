using Azure;
using Microsoft.Extensions.DependencyInjection;
using TableStorage.Tests.Contexts;

namespace TableStorage.Tests.Infrastructure;

/// <summary>
/// xUnit collection fixture for sharing Azurite container across tests
/// </summary>
public sealed class AzuriteFixture : IAsyncLifetime
{
    public const string DevelopmentStorageConnectionString = "UseDevelopmentStorage=true";

#if TestContainers
    private AzuriteContainer? _azuriteContainer;
#endif

    public string ConnectionString { get; private set; } = DevelopmentStorageConnectionString;

#if TestContainers
    public async ValueTask InitializeAsync()
    {
        _azuriteContainer = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:latest").Build();

        await _azuriteContainer.StartAsync(TestContext.Current.CancellationToken);
        ConnectionString = _azuriteContainer.GetConnectionString();
    }

    public async ValueTask DisposeAsync()
    {
        if (_azuriteContainer is not null)
        {
            await _azuriteContainer.DisposeAsync();
        }
    }
#else
    public ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
#endif
}

/// <summary>
/// xUnit collection definition to share Azurite fixture
/// </summary>
[CollectionDefinition(CollectionName)]
public sealed class AzuriteCollection : ICollectionFixture<AzuriteFixture>
{
    public const string CollectionName = "Azurite Collection";
}

/// <summary>
/// Lightweight base class for tests that share the Azurite collection fixture
/// </summary>
[Collection(AzuriteCollection.CollectionName)]
public abstract class AzuriteCollectionTestBase(AzuriteFixture azuriteFixture) : IAsyncLifetime
{
    private readonly List<ServiceProvider> _serviceProviders = [];

    protected AzuriteFixture AzuriteFixture { get; } = azuriteFixture;
    protected string ConnectionString => AzuriteFixture.ConnectionString;

    public virtual ValueTask InitializeAsync() => ValueTask.CompletedTask;

    public virtual async ValueTask DisposeAsync()
    {
        foreach (ServiceProvider provider in _serviceProviders)
        {
            await provider.DisposeAsync();
        }

        _serviceProviders.Clear();
    }

    protected ServiceProvider BuildServiceProvider(Action<IServiceCollection> configureServices)
    {
        ServiceCollection services = new();
        configureServices(services);
        ServiceProvider provider = services.BuildServiceProvider();
        _serviceProviders.Add(provider);
        return provider;
    }

    protected T Resolve<T>(Action<IServiceCollection> configureServices) where T : notnull
        => BuildServiceProvider(configureServices).GetRequiredService<T>();
}

/// <summary>
/// Base class for tests that need access to Azurite and the TableStorage context
/// </summary>
public abstract class AzuriteTestBase(AzuriteFixture azuriteFixture) : AzuriteCollectionTestBase(azuriteFixture)
{
    protected MyTableContext Context { get; private set; } = null!;

    public override ValueTask InitializeAsync()
    {
        Context = Resolve<MyTableContext>(services =>
            services.AddMyTableContext(ConnectionString,
                configure: x =>
                {
                    x.CreateTableIfNotExists = CreateIfNotExistsMode.Once;
                },
                configureBlobs: x =>
                {
                    x.CreateContainerIfNotExists = CreateIfNotExistsMode.Once;
                    x.Serializer = new HybridSerializer();
                    x.EnableCompilationAtRuntime();
                }));

        // Clean up any existing data before each test
        return CleanupAllTables();
    }

    protected async ValueTask CleanupAllTables()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;

        await TryDeleteAllAsync(() => Context.Models1.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models2.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models3.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models4.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models5.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models1Blob.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models4Blob.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models2Blob.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models5Blob.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.Models5BlobInJson.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelBothKeysInBase.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelPartitionKeyInBase.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelRowKeyInBase.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelNoKeysInBase.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelBothKeysInBaseWithPartial.Where(_ => true).BatchDeleteAsync(cancellationToken));
        await TryDeleteAllAsync(() => Context.ModelBothKeysInBaseWithOverride.Where(_ => true).BatchDeleteAsync(cancellationToken));

        static async ValueTask TryDeleteAllAsync(Func<Task<int>> deleteAsync)
        {
            try
            {
                await deleteAsync();
            }
            catch (RequestFailedException ex) when (ex.Status == 404)
            {
                // Table or container has not been created yet.
            }
        }
    }
}
