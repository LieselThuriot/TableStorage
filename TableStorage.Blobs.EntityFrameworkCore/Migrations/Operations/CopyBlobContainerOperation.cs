using TableStorage.EntityFrameworkCore.Migrations;

namespace TableStorage.Blobs.EntityFrameworkCore.Migrations.Operations;

/// <summary>
/// Copies all blobs from one Azure Blob Storage container to another.
/// </summary>
public sealed class CopyBlobContainerOperation : StorageMigrationOperation
{
    public CopyBlobContainerOperation(string sourceContainerName, string targetContainerName, bool overwrite = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceContainerName);
        ArgumentException.ThrowIfNullOrWhiteSpace(targetContainerName);

        if (string.Equals(sourceContainerName, targetContainerName, StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("Source and target container names must differ.", nameof(targetContainerName));
        }

        SourceContainerName = sourceContainerName;
        TargetContainerName = targetContainerName;
        Overwrite = overwrite;
    }

    public string SourceContainerName { get; }

    public string TargetContainerName { get; }

    public bool Overwrite { get; }
}
