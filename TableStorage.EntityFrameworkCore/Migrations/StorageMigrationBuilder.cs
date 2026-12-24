using Microsoft.EntityFrameworkCore.Metadata;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Collects the operations of a migration, in execution order.
/// </summary>
public sealed class StorageMigrationBuilder(IModel model)
{
    private readonly List<StorageMigrationOperation> _operations = [];

    public IModel Model { get; } = model ?? throw new ArgumentNullException(nameof(model));

    public IReadOnlyList<StorageMigrationOperation> Operations => _operations;

    /// <summary>
    /// Adds an operation. Intended for extension methods that provide additional operation types.
    /// </summary>
    public StorageMigrationBuilder AddOperation(StorageMigrationOperation operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        _operations.Add(operation);
        return this;
    }

    /// <inheritdoc cref="CustomMigrationOperation"/>
    public StorageMigrationBuilder Execute(Func<StorageMigrationContext, CancellationToken, Task> action)
        => AddOperation(new CustomMigrationOperation(action));
}