using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace TableStorage.Blobs.EntityFrameworkCore.Metadata.Conventions;

public sealed class BlobStorageConventionSetPlugin(
    ProviderConventionSetBuilderDependencies dependencies,
    IDbContextOptions contextOptions) : IConventionSetPlugin
{
    private readonly ProviderConventionSetBuilderDependencies _dependencies = dependencies ?? throw new ArgumentNullException(nameof(dependencies));
    private readonly IDbContextOptions _contextOptions = contextOptions ?? throw new ArgumentNullException(nameof(contextOptions));

    public ConventionSet ModifyConventions(ConventionSet conventionSet)
    {
        ArgumentNullException.ThrowIfNull(conventionSet);

        conventionSet.EntityTypeAddedConventions.Add(new BlobTagConvention(_dependencies, _contextOptions));

        return conventionSet;
    }
}
