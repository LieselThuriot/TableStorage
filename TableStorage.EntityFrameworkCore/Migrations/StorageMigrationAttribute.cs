using TableStorage.EntityFrameworkCore.Migrations.Internal;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Identifies a <see cref="StorageMigration"/>. Migrations are applied in ordinal order of their <see cref="Id"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false)]
public sealed class StorageMigrationAttribute : Attribute
{
    public StorageMigrationAttribute(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);

        // The id is used verbatim as a history key, so reject unusable ids before any migration runs.
        if (id.Any(StorageMigrationKeys.IsInvalidKeyCharacter))
        {
            throw new ArgumentException($"Migration id '{id}' can't contain '/', '\\', '#', '?' or control characters.", nameof(id));
        }

        if (id is StorageMigration.InitialDatabase or StorageMigrationKeys.LockKey)
        {
            throw new ArgumentException($"Migration id '{id}' is reserved.", nameof(id));
        }

        Id = id;
    }

    public string Id { get; }
}