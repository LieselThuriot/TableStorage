using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TableStorage.EntityFrameworkCore.Metadata;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageBlobPropertyBuilderExtensions
{
    public static PropertyBuilder IsBlobTag(this PropertyBuilder propertyBuilder, bool isTag = true)
    {
        ArgumentNullException.ThrowIfNull(propertyBuilder);

        propertyBuilder.Metadata.SetAnnotation(TableStorageAnnotationNames.IsBlobTag, isTag);

        return propertyBuilder;
    }

    public static PropertyBuilder<TProperty> IsBlobTag<TProperty>(this PropertyBuilder<TProperty> propertyBuilder, bool isTag = true)
    {
        ArgumentNullException.ThrowIfNull(propertyBuilder);

        propertyBuilder.Metadata.SetAnnotation(TableStorageAnnotationNames.IsBlobTag, isTag);

        return propertyBuilder;
    }
}
