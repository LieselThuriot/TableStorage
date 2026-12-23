using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;

namespace TableStorage.EntityFrameworkCore.Metadata.Conventions;

public sealed class TableStorageDiscriminatorConvention : IModelFinalizingConvention
{
    private readonly Dictionary<Type, PropertyInfo?> _dbSetProperties;

    public TableStorageDiscriminatorConvention(ProviderConventionSetBuilderDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);

        _dbSetProperties = [];
        if (dependencies.ContextType is { } contextType && contextType != typeof(DbContext))
        {
            foreach (DbSetProperty set in dependencies.SetFinder.FindSets(contextType))
            {
                if (_dbSetProperties.ContainsKey(set.Type))
                {
                    _dbSetProperties[set.Type] = null;
                }
                else
                {
                    _dbSetProperties[set.Type] = FindDbSetProperty(contextType, set.Name);
                }
            }
        }
    }

    public void ProcessModelFinalizing(
        IConventionModelBuilder modelBuilder,
        IConventionContext<IConventionModelBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        foreach (IConventionEntityType rootEntityType in modelBuilder.Metadata.GetEntityTypes())
        {
            if (rootEntityType.BaseType is not null || !rootEntityType.GetDerivedTypes().Any())
            {
                continue;
            }

            string? storageKind = rootEntityType.GetStorageKind();
            if (storageKind is not null
                && !string.Equals(storageKind, TableStorageAnnotationNames.TableKind, StringComparison.Ordinal)
                && !string.Equals(storageKind, TableStorageAnnotationNames.BlobKind, StringComparison.Ordinal)
                && !string.Equals(storageKind, TableStorageAnnotationNames.AppendBlobKind, StringComparison.Ordinal))
            {
                continue;
            }

            IConventionDiscriminatorBuilder? discriminatorBuilder = ConfigureDiscriminatorProperty(rootEntityType);
            ConfigureDiscriminatorValues(rootEntityType, discriminatorBuilder);
        }
    }

    private IConventionDiscriminatorBuilder? ConfigureDiscriminatorProperty(IConventionEntityType rootEntityType)
    {
        if (rootEntityType.GetDiscriminatorPropertyConfigurationSource() == ConfigurationSource.Explicit)
        {
            return null;
        }

        PropertyInfo? dbSetProperty = _dbSetProperties.GetValueOrDefault(rootEntityType.ClrType);
        TableDiscriminatorAttribute? discriminatorAttribute =
            dbSetProperty?.GetCustomAttribute<TableDiscriminatorAttribute>(inherit: true)
            ?? rootEntityType.ClrType.GetCustomAttribute<TableDiscriminatorAttribute>(inherit: true);

        string discriminatorName;
        Type discriminatorType;
        bool fromDataAnnotation;

        if (discriminatorAttribute is not null)
        {
            fromDataAnnotation = true;
            if (discriminatorAttribute.Mode is { } mode)
            {
                discriminatorName = mode switch
                {
                    TableDiscriminatorMode.DollarType => TableStorageAnnotationNames.DefaultDiscriminatorPropertyName,
                    TableDiscriminatorMode.PartitionKey => rootEntityType.GetPartitionKeyPropertyName(),
                    TableDiscriminatorMode.RowKey => rootEntityType.GetRowKeyPropertyName(),
                    _ => throw new InvalidOperationException($"Unsupported {nameof(TableDiscriminatorMode)} value '{mode}'.")
                };
                discriminatorType = mode == TableDiscriminatorMode.DollarType
                    ? typeof(string)
                    : ResolvePropertyType(rootEntityType, discriminatorName);
            }
            else
            {
                discriminatorName = discriminatorAttribute.ColumnName!;
                discriminatorType = ResolvePropertyType(rootEntityType, discriminatorName);
            }
        }
        else
        {
            fromDataAnnotation = false;
            discriminatorName = TableStorageAnnotationNames.DefaultDiscriminatorPropertyName;
            discriminatorType = typeof(string);
        }

        IConventionProperty? oldDiscriminator = rootEntityType.FindDiscriminatorProperty();

        IConventionDiscriminatorBuilder? discriminatorBuilder = rootEntityType.Builder.HasDiscriminator(
            discriminatorName,
            discriminatorType,
            fromDataAnnotation);

        if (discriminatorBuilder is null)
        {
            return null;
        }

        if (oldDiscriminator is not null
            && !string.Equals(oldDiscriminator.Name, discriminatorName, StringComparison.Ordinal)
            && oldDiscriminator.IsShadowProperty()
            && oldDiscriminator.GetConfigurationSource() == ConfigurationSource.Convention)
        {
            rootEntityType.RemoveProperty(oldDiscriminator);
        }

        return discriminatorBuilder;
    }

    private void ConfigureDiscriminatorValues(
        IConventionEntityType rootEntityType,
        IConventionDiscriminatorBuilder? discriminatorBuilder)
    {
        Dictionary<Type, object> customValues = CollectDerivedDiscriminatorValues(rootEntityType);

        foreach (IConventionEntityType entityType in rootEntityType.GetDerivedTypesInclusive())
        {
            if (entityType.ClrType.IsAbstract)
            {
                continue;
            }

            if (customValues.TryGetValue(entityType.ClrType, out object? customValue))
            {
                SetDiscriminatorValue(entityType, discriminatorBuilder, customValue, fromDataAnnotation: true);
            }
            else
            {
                SetDiscriminatorValue(entityType, discriminatorBuilder, entityType.ClrType.Name, fromDataAnnotation: false);
            }
        }
    }

    private Dictionary<Type, object> CollectDerivedDiscriminatorValues(IConventionEntityType rootEntityType)
    {
        Dictionary<Type, object> customValues = [];

        foreach (IConventionEntityType entityType in rootEntityType.GetDerivedTypesInclusive())
        {
            foreach (TableDerivedTypeAttribute attribute in entityType.ClrType.GetCustomAttributes<TableDerivedTypeAttribute>(inherit: false))
            {
                if (attribute.DiscriminatorValue is not null)
                {
                    customValues[attribute.DerivedType] = attribute.DiscriminatorValue;
                }
            }
        }

        foreach (IConventionEntityType entityType in rootEntityType.GetDerivedTypesInclusive())
        {
            PropertyInfo? dbSetProperty = _dbSetProperties.GetValueOrDefault(entityType.ClrType);
            if (dbSetProperty is null)
            {
                continue;
            }

            foreach (TableDerivedTypeAttribute attribute in dbSetProperty.GetCustomAttributes<TableDerivedTypeAttribute>(inherit: true))
            {
                if (attribute.DiscriminatorValue is not null)
                {
                    customValues[attribute.DerivedType] = attribute.DiscriminatorValue;
                }
            }
        }

        return customValues;
    }

    private static void SetDiscriminatorValue(
        IConventionEntityType entityType,
        IConventionDiscriminatorBuilder? discriminatorBuilder,
        object value,
        bool fromDataAnnotation)
    {
        if (discriminatorBuilder is not null)
        {
            discriminatorBuilder.HasValue(entityType, value, fromDataAnnotation);
            return;
        }

        ConfigurationSource? existingSource = entityType.GetDiscriminatorValueConfigurationSource();
        ConfigurationSource targetSource = fromDataAnnotation
            ? ConfigurationSource.DataAnnotation
            : ConfigurationSource.Convention;

        if (targetSource.Overrides(existingSource))
        {
            entityType.SetDiscriminatorValue(value, fromDataAnnotation);
        }
    }

    private static Type ResolvePropertyType(IConventionEntityType rootEntityType, string propertyName)
    {
        IConventionProperty? existingProperty = rootEntityType.FindProperty(propertyName);
        if (existingProperty is not null)
        {
            return existingProperty.ClrType;
        }

        for (Type? current = rootEntityType.ClrType; current is not null && current != typeof(object); current = current.BaseType)
        {
            PropertyInfo? clrProperty = current.GetProperty(
                propertyName,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (clrProperty is not null)
            {
                return clrProperty.PropertyType;
            }
        }

        return typeof(string);
    }

    private static PropertyInfo? FindDbSetProperty(Type contextType, string name)
    {
        for (Type? current = contextType; current is not null && current != typeof(DbContext); current = current.BaseType)
        {
            PropertyInfo? property = current.GetProperty(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                return property;
            }
        }

        return null;
    }
}
