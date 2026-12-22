using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using TableStorage.EntityFrameworkCore.Metadata.Conventions;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageConventionSetBuilder(ProviderConventionSetBuilderDependencies dependencies)
    : ProviderConventionSetBuilder(dependencies)
{
    public override ConventionSet CreateConventionSet()
    {
        ConventionSet conventionSet = base.CreateConventionSet();

        conventionSet.Remove(typeof(KeyDiscoveryConvention));
        conventionSet.EntityTypeAddedConventions.Add(new TableSetConvention(Dependencies));

        return conventionSet;
    }
}
