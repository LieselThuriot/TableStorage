using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TableStorage.EntityFrameworkCore.Metadata;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageBlobEntityTypeBuilderExtensions
{
    public static EntityTypeBuilder ToBlobContainer(this EntityTypeBuilder entityTypeBuilder, string containerName)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.BlobKind);
        entityTypeBuilder.Metadata.SetBlobContainerName(containerName);

        return entityTypeBuilder;
    }

    public static EntityTypeBuilder<TEntity> ToBlobContainer<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder, string containerName)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.BlobKind);
        entityTypeBuilder.Metadata.SetBlobContainerName(containerName);

        return entityTypeBuilder;
    }

    public static EntityTypeBuilder ToAppendBlobContainer(this EntityTypeBuilder entityTypeBuilder, string containerName)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.AppendBlobKind);
        entityTypeBuilder.Metadata.SetBlobContainerName(containerName);

        return entityTypeBuilder;
    }

    public static EntityTypeBuilder<TEntity> ToAppendBlobContainer<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder, string containerName)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.AppendBlobKind);
        entityTypeBuilder.Metadata.SetBlobContainerName(containerName);

        return entityTypeBuilder;
    }
}
