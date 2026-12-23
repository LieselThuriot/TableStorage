using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Metadata;

namespace Microsoft.EntityFrameworkCore;

public static class TableStorageBlobEntityTypeExtensions
{
    public static string GetBlobContainerName(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        for (IReadOnlyEntityType? current = entityType; current is not null; current = current.BaseType)
        {
            if (current[TableStorageAnnotationNames.BlobContainerName] is string containerName)
            {
                return containerName;
            }
        }

        return entityType.GetRootType().GetTableName().ToLowerInvariant();
    }

    public static void SetBlobContainerName(this IMutableEntityType entityType, string? containerName)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.BlobContainerName, containerName);
    }

    public static string? SetBlobContainerName(this IConventionEntityType entityType, string? containerName, bool fromDataAnnotation = false)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        return entityType.SetOrRemoveAnnotation(TableStorageAnnotationNames.BlobContainerName, containerName, fromDataAnnotation)?.Value as string;
    }

    public static IReadOnlyCollection<string> GetBlobTagPropertyNames(this IReadOnlyEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        List<string> names = [];
        foreach (IReadOnlyProperty property in entityType.GetProperties())
        {
            if (property[TableStorageAnnotationNames.IsBlobTag] is true)
            {
                names.Add(property.Name);
            }
        }

        return names;
    }
}
