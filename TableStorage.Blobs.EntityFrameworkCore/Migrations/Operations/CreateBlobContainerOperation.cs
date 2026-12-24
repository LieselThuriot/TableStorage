using Azure.Storage.Blobs.Models;
using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Creates an Azure Blob Storage container if it does not already exist.
/// </summary>
public sealed class CreateBlobContainerOperation : StorageMigrationOperation
{
    public CreateBlobContainerOperation(string containerName, PublicAccessType publicAccessType = PublicAccessType.None)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(containerName);

        ContainerName = containerName;
        PublicAccessType = publicAccessType;
    }

    public string ContainerName { get; }

    public PublicAccessType PublicAccessType { get; }
}
