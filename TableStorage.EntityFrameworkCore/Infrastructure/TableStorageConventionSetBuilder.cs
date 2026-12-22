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

        TableSetConvention tableSetConvention = new(Dependencies);
        conventionSet.EntityTypeAddedConventions.Add(tableSetConvention);
        conventionSet.EntityTypeBaseTypeChangedConventions.Add(tableSetConvention);
        conventionSet.ModelFinalizingConventions.Add(new TableStorageDiscriminatorConvention(Dependencies));

        return conventionSet;
    }
}
