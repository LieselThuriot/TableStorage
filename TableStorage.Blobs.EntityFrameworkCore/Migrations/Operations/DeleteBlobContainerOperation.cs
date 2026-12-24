using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Deletes an Azure Blob Storage container if it exists.
/// </summary>
public sealed class DeleteBlobContainerOperation : StorageMigrationOperation
{
    public DeleteBlobContainerOperation(string containerName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        ContainerName = containerName;
    }

    public string ContainerName { get; }
}
