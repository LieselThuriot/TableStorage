namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Runs custom code as part of a migration.
/// </summary>
/// <param name="action">The callback to run.</param>
public sealed class CustomMigrationOperation(Func<StorageMigrationContext, CancellationToken, Task> action)
    : StorageMigrationOperation
{
    public Func<StorageMigrationContext, CancellationToken, Task> Action { get; } = action ?? throw new ArgumentNullException(nameof(action));
}