using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using Microsoft.Extensions.DependencyInjection.Extensions;
using TableStorage.Blobs.EntityFrameworkCore.Metadata.Conventions;
using TableStorage.Blobs.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Storage;

namespace Microsoft.Extensions.DependencyInjection;

public static class BlobStorageServiceCollectionExtensions
{
    public static IServiceCollection AddEntityFrameworkBlobStorage(this IServiceCollection serviceCollection)
    {
        ArgumentNullException.ThrowIfNull(serviceCollection);

        serviceCollection.AddEntityFrameworkTableStorage();

        serviceCollection.TryAddScoped<BlobStorageClientProvider>();
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Singleton<IStorageModelValidator, BlobStorageEntityTypeValidator>());
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IStorageBackend, BlobStorageBackend>());
        serviceCollection.TryAddEnumerable(ServiceDescriptor.Scoped<IConventionSetPlugin, BlobStorageConventionSetPlugin>());

        return serviceCollection;
    }
}
