using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Provides access to the current context while a migration is executing.
/// </summary>
public sealed class StorageMigrationContext(DbContext context, IServiceProvider serviceProvider)
{
    public DbContext Context { get; } = context ?? throw new ArgumentNullException(nameof(context));

    /// <summary>
    /// The context's scoped internal service provider. Configured service clients are available through their client
    /// provider, such as <see cref="TableStorageClientProvider"/>.
    /// </summary>
    public IServiceProvider ServiceProvider { get; } = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));

    public IModel Model => Context.Model;
}