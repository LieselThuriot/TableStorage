using Microsoft.EntityFrameworkCore.Metadata.Builders;
using TableStorage.EntityFrameworkCore.Metadata;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageEntityTypeBuilderExtensions
{
    public static EntityTypeBuilder ToTableStorage(this EntityTypeBuilder entityTypeBuilder, string tableName)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.TableKind);
        entityTypeBuilder.Metadata.SetTableName(tableName);

        return entityTypeBuilder;
    }

    public static EntityTypeBuilder<TEntity> ToTableStorage<TEntity>(this EntityTypeBuilder<TEntity> entityTypeBuilder, string tableName)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);
        ArgumentException.ThrowIfNullOrWhiteSpace(tableName);

        entityTypeBuilder.Metadata.SetStorageKind(TableStorageAnnotationNames.TableKind);
        entityTypeBuilder.Metadata.SetTableName(tableName);

        return entityTypeBuilder;
    }
}
