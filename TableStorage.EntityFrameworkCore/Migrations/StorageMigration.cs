using Microsoft.EntityFrameworkCore.Infrastructure;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Base class for storage migrations. Concrete migrations must be annotated with <see cref="StorageMigrationAttribute"/>
/// and with a <see cref="DbContextAttribute"/> that specifies the exact context type they belong to; others are ignored.
/// </summary>
public abstract class StorageMigration
{
    /// <summary>
    /// The target that reverts every applied migration.
    /// </summary>
    public const string InitialDatabase = "0";

    /// <summary>
    /// Declares the operations that apply this migration. Side effects belong in
    /// <see cref="StorageMigrationBuilder.Execute"/>, because every migration is built before the first one is executed.
    /// </summary>
    public abstract void Up(StorageMigrationBuilder migrationBuilder);

    /// <summary>
    /// Declares the operations that revert this migration.
    /// </summary>
    public virtual void Down(StorageMigrationBuilder migrationBuilder)
        => throw new NotSupportedException($"Migration '{GetType().Name}' does not support rolling back (Down).");
}