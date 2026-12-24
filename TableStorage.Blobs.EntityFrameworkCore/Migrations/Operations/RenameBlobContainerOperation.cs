using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Renames an Azure Blob Storage container by copying all blobs to the new container and deleting the old container.
/// </summary>
public sealed class RenameBlobContainerOperation : StorageMigrationOperation
{
    public RenameBlobContainerOperation(string oldContainerName, string newContainerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(oldContainerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(newContainerName);

        if (string.Equals(oldContainerName, newContainerName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Old and new container names must differ.", nameof(newContainerName));
        }

        OldContainerName = oldContainerName;
        NewContainerName = newContainerName;
    }

    public string OldContainerName { get; }

    public string NewContainerName { get; }
}
