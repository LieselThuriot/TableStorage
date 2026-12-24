namespace TableStorage.EntityFrameworkCore.Migrations;

public sealed class CustomMigrationOperationExecutor : IStorageMigrationOperationExecutor
{
    public bool CanExecute(StorageMigrationOperation operation) => operation is CustomMigrationOperation;

    public Task ExecuteAsync(StorageMigrationOperation operation, StorageMigrationContext context, CancellationToken cancellationToken = default)
        => ((CustomMigrationOperation)operation).Action(context, cancellationToken);
}