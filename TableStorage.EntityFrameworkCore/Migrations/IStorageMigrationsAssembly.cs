using System.Reflection;

namespace TableStorage.EntityFrameworkCore.Migrations;

public interface IStorageMigrationsAssembly
{
    public Assembly Assembly { get; }

    /// <summary>
    /// The migration types of the current context by id, in ordinal id order.
    /// </summary>
    public IReadOnlyDictionary<string, Type> Migrations { get; }

    public StorageMigration CreateMigration(string migrationId);
}