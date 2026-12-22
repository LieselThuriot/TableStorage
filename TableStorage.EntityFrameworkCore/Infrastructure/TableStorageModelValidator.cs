using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageModelValidator(
    ModelValidatorDependencies dependencies,
    IEnumerable<IStorageModelValidator> validators)
    : ModelValidator(dependencies)
{
    private readonly IStorageModelValidator[] _validators = [.. validators];

    public override void Validate(IModel model, IDiagnosticsLogger<DbLoggerCategory.Model.Validation> logger)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(logger);

        foreach (IEntityType entityType in model.GetEntityTypes())
        {
            IStorageModelValidator? validator = null;
            foreach (IStorageModelValidator candidate in _validators)
            {
                if (candidate.CanHandle(entityType))
                {
                    validator = candidate;
                    break;
                }
            }

            if (validator is null)
            {
                throw new InvalidOperationException(
                    $"No storage backend validator is registered for entity type '{entityType.DisplayName()}' with storage kind '{entityType.GetStorageKind() ?? "(default)"}'.");
            }

            validator.ValidateEntityType(entityType, logger);
        }

        base.Validate(model, logger);
    }
}
