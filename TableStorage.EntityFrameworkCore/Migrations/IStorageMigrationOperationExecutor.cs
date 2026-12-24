namespace TableStorage.EntityFrameworkCore.Migrations;

public interface IStorageMigrationOperationExecutor
{
    public bool CanExecute(StorageMigrationOperation operation);

    public Task ExecuteAsync(StorageMigrationOperation operation, StorageMigrationContext context, CancellationToken cancellationToken = default);
}