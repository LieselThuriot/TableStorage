using System.Reflection;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Discovers migrations in the configured migrations assembly, or in the assembly of the context by default.
/// </summary>
/// <remarks>
/// As in EF Core, only migrations whose <see cref="DbContextAttribute"/> specifies exactly the current context type are
/// used, so multiple contexts can share an assembly.
/// </remarks>
public sealed class StorageMigrationsAssembly : IStorageMigrationsAssembly
{
    private readonly Type _contextType;
    private readonly Lazy<IReadOnlyDictionary<string, Type>> _migrations;

    public StorageMigrationsAssembly(ICurrentDbContext currentDbContext, IDbContextOptions contextOptions)
    {
        ArgumentNullException.ThrowIfNull(currentDbContext);
        ArgumentNullException.ThrowIfNull(contextOptions);

        _contextType = currentDbContext.Context.GetType();
        TableStorageOptionsExtension? extension = contextOptions.FindExtension<TableStorageOptionsExtension>();
        Assembly = extension?.MigrationsAssembly
            ?? (extension?.MigrationsAssemblyName is { } assemblyName
                ? Assembly.Load(new AssemblyName(assemblyName))
                : _contextType.Assembly);
        _migrations = new Lazy<IReadOnlyDictionary<string, Type>>(FindMigrations);
    }

    public Assembly Assembly { get; }

    public IReadOnlyDictionary<string, Type> Migrations => _migrations.Value;

    public StorageMigration CreateMigration(string migrationId)
    {
        ArgumentNullException.ThrowIfNull(migrationId);

        if (!Migrations.TryGetValue(migrationId, out Type? type))
        {
            throw new InvalidOperationException(
                $"The migration '{migrationId}' was not found in assembly '{Assembly.GetName().Name}' for context '{_contextType.Name}'.");
        }

        try
        {
            return (StorageMigration)Activator.CreateInstance(type)!;
        }
        catch (MissingMethodException ex)
        {
            throw new InvalidOperationException($"The migration '{type.FullName}' must have a public parameterless constructor.", ex);
        }
    }

    private SortedList<string, Type> FindMigrations()
    {
        SortedList<string, Type> migrations = [with(StringComparer.Ordinal)];

        foreach (Type type in GetLoadableTypes(Assembly))
        {
            if (type.IsAbstract
                || type.ContainsGenericParameters
                || !type.IsSubclassOf(typeof(StorageMigration))
                || type.GetCustomAttribute<DbContextAttribute>()?.ContextType != _contextType
                || type.GetCustomAttribute<StorageMigrationAttribute>() is not { } attribute)
            {
                continue;
            }

            if (!migrations.TryAdd(attribute.Id, type))
            {
                throw new InvalidOperationException(
                    $"The migrations '{migrations[attribute.Id].FullName}' and '{type.FullName}' for context '{_contextType.Name}' have the same id '{attribute.Id}'.");
            }
        }

        return migrations;
    }

    private static IEnumerable<Type> GetLoadableTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}