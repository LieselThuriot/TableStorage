using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;

namespace TableStorage.EntityFrameworkCore.Storage;

public interface IStorageModelValidator
{
    public string StorageKind { get; }

    public bool CanHandle(IReadOnlyEntityType entityType);

    public void ValidateEntityType(IEntityType entityType, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger);
}
