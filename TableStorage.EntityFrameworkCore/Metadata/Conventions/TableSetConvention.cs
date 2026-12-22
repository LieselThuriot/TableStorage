using System.ComponentModel.DataAnnotations.Schema;
using System.Reflection;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using TableStorage.EntityFrameworkCore.Metadata.Internal;

namespace TableStorage.EntityFrameworkCore.Metadata.Conventions;

public sealed class TableSetConvention : IEntityTypeAddedConvention, IEntityTypeBaseTypeChangedConvention
{
    private sealed record DbSetEntry(string Name, PropertyInfo? Property);

    private static readonly string[] s_dictionaryPropertyNames =
    [
        nameof(IDictionary<string, object>.Keys),
        nameof(IDictionary<string, object>.Values),
        nameof(ICollection<KeyValuePair<string, object>>.Count),
        nameof(ICollection<KeyValuePair<string, object>>.IsReadOnly)
    ];

    private readonly Dictionary<Type, DbSetEntry?> _sets;

    public TableSetConvention(ProviderConventionSetBuilderDependencies dependencies)
    {
        ArgumentNullException.ThrowIfNull(dependencies);

        _sets = [];
        if (dependencies.ContextType is { } contextType && contextType != typeof(DbContext))
        {
            foreach (DbSetProperty set in dependencies.SetFinder.FindSets(contextType))
            {
                if (_sets.ContainsKey(set.Type))
                {
                    _sets[set.Type] = null;
                }
                else
                {
                    _sets[set.Type] = new DbSetEntry(set.Name, FindDbSetProperty(contextType, set.Name));
                }
            }
        }
    }

    public void ProcessEntityTypeAdded(
        IConventionEntityTypeBuilder entityTypeBuilder,
        IConventionContext<IConventionEntityTypeBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);

        IConventionEntityType entityType = entityTypeBuilder.Metadata;
        TableSetAttributeInfo? attributeInfo = TableSetAttributeInfo.Find(entityType.ClrType);
        if (attributeInfo is not null)
        {
            ConfigureTableSetEntity(entityTypeBuilder, attributeInfo);
        }

        RegisterDerivedTypes(entityTypeBuilder);
    }

    public void ProcessEntityTypeBaseTypeChanged(
        IConventionEntityTypeBuilder entityTypeBuilder,
        IConventionEntityType? newBaseType,
        IConventionEntityType? oldBaseType,
        IConventionContext<IConventionEntityType> context)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);

        if (newBaseType is null)
        {
            return;
        }

        IConventionEntityType entityType = entityTypeBuilder.Metadata;
        TableSetAttributeInfo? attributeInfo = TableSetAttributeInfo.Find(entityType.ClrType);
        if (attributeInfo is null)
        {
            return;
        }

        IConventionAnnotation? tableNameAnnotation = entityType.FindAnnotation(TableStorageAnnotationNames.TableName);
        if (tableNameAnnotation is not null && tableNameAnnotation.GetConfigurationSource() == ConfigurationSource.Convention)
        {
            entityType.RemoveAnnotation(TableStorageAnnotationNames.TableName);
        }

        ConfigureHierarchyRoot(entityType.GetRootType(), attributeInfo);
        ConfigureSystemProperties(entityTypeBuilder, entityType.ClrType);
    }

    private void ConfigureTableSetEntity(IConventionEntityTypeBuilder entityTypeBuilder, TableSetAttributeInfo attributeInfo)
    {
        IConventionEntityType entityType = entityTypeBuilder.Metadata;
        Type clrType = entityType.ClrType;

        IgnoreDictionaryProperties(entityTypeBuilder, clrType);

        string pkName = attributeInfo.EffectivePartitionKey;
        string rkName = attributeInfo.EffectiveRowKey;

        IgnoreRawKeysIfAliased(entityTypeBuilder, pkName, rkName);

        entityType.SetPartitionKeyPropertyName(pkName, fromDataAnnotation: false);
        entityType.SetRowKeyPropertyName(rkName, fromDataAnnotation: false);

        if (entityType.BaseType is null)
        {
            if (entityType.GetStorageKind() is null && !attributeInfo.DisableTables)
            {
                entityType.SetStorageKind(TableStorageAnnotationNames.TableKind, fromDataAnnotation: false);
            }

            ApplyTableNameAndAttributes(entityType, clrType);

            if (FindProperty(clrType, pkName) is not null && FindProperty(clrType, rkName) is not null)
            {
                entityTypeBuilder.PrimaryKey([pkName, rkName]);
            }
        }
        else
        {
            ConfigureHierarchyRoot(entityType.GetRootType(), attributeInfo);
        }

        ConfigureSystemProperties(entityTypeBuilder, clrType);
    }

    private void ConfigureHierarchyRoot(IConventionEntityType rootType, TableSetAttributeInfo derivedAttributeInfo)
    {
        IConventionEntityTypeBuilder rootBuilder = rootType.Builder;
        Type rootClrType = rootType.ClrType;

        IgnoreDictionaryProperties(rootBuilder, rootClrType);

        if (rootType[TableStorageAnnotationNames.PartitionKeyProperty] is null)
        {
            rootType.SetPartitionKeyPropertyName(derivedAttributeInfo.EffectivePartitionKey, fromDataAnnotation: false);
        }

        if (rootType[TableStorageAnnotationNames.RowKeyProperty] is null)
        {
            rootType.SetRowKeyPropertyName(derivedAttributeInfo.EffectiveRowKey, fromDataAnnotation: false);
        }

        string pkName = rootType.GetPartitionKeyPropertyName();
        string rkName = rootType.GetRowKeyPropertyName();

        IgnoreRawKeysIfAliased(rootBuilder, pkName, rkName);

        if (rootType.GetStorageKind() is null && !derivedAttributeInfo.DisableTables)
        {
            rootType.SetStorageKind(TableStorageAnnotationNames.TableKind, fromDataAnnotation: false);
        }

        ApplyTableNameAndAttributes(rootType, rootClrType);

        if (FindProperty(rootClrType, pkName) is not null && FindProperty(rootClrType, rkName) is not null)
        {
            rootBuilder.PrimaryKey([pkName, rkName]);
        }

        ConfigureSystemProperties(rootBuilder, rootClrType);
    }

    private void ApplyTableNameAndAttributes(IConventionEntityType entityType, Type clrType)
    {
        DbSetEntry? dbSetEntry = _sets.GetValueOrDefault(clrType);
        if (dbSetEntry is not null)
        {
            entityType.SetTableName(dbSetEntry.Name, fromDataAnnotation: false);
        }

        PropertyInfo? dbSetProperty = dbSetEntry?.Property;
        TableStorageAttribute? propertyTableStorage = dbSetProperty?.GetCustomAttribute<TableStorageAttribute>(inherit: true);
        TableStorageAttribute? classTableStorage = clrType.GetCustomAttribute<TableStorageAttribute>(inherit: true);
        TableAttribute? propertyTable = dbSetProperty?.GetCustomAttribute<TableAttribute>(inherit: true);
        TableAttribute? classTable = clrType.GetCustomAttribute<TableAttribute>(inherit: true);

        if (propertyTableStorage is not null || classTableStorage is not null)
        {
            entityType.SetStorageKind(TableStorageAnnotationNames.TableKind, fromDataAnnotation: true);
        }

        string? explicitTableName = FirstNonWhiteSpace(
            propertyTableStorage?.Name,
            propertyTable?.Name,
            classTableStorage?.Name,
            classTable?.Name);

        if (explicitTableName is not null)
        {
            entityType.SetTableName(explicitTableName, fromDataAnnotation: true);
        }
    }

    private void RegisterDerivedTypes(IConventionEntityTypeBuilder entityTypeBuilder)
    {
        IConventionEntityType entityType = entityTypeBuilder.Metadata;
        Type baseClrType = entityType.ClrType;
        PropertyInfo? dbSetProperty = _sets.GetValueOrDefault(baseClrType)?.Property;

        if (dbSetProperty is not null)
        {
            RegisterDerivedTypesFromAttributes(
                entityTypeBuilder,
                baseClrType,
                dbSetProperty.GetCustomAttributes<TableDerivedTypeAttribute>(inherit: true));
        }

        RegisterDerivedTypesFromAttributes(
            entityTypeBuilder,
            baseClrType,
            baseClrType.GetCustomAttributes<TableDerivedTypeAttribute>(inherit: false));
    }

    private static void RegisterDerivedTypesFromAttributes(
        IConventionEntityTypeBuilder entityTypeBuilder,
        Type baseClrType,
        IEnumerable<TableDerivedTypeAttribute> attributes)
    {
        foreach (TableDerivedTypeAttribute attribute in attributes)
        {
            if (!baseClrType.IsAssignableFrom(attribute.DerivedType) || attribute.DerivedType == baseClrType)
            {
                throw new InvalidOperationException(
                    $"Type '{attribute.DerivedType.FullName}' specified in [TableDerivedType] on '{baseClrType.FullName}' must derive from '{baseClrType.FullName}'.");
            }

            entityTypeBuilder.ModelBuilder.Entity(attribute.DerivedType, fromDataAnnotation: true);
        }
    }

    private static void IgnoreDictionaryProperties(IConventionEntityTypeBuilder entityTypeBuilder, Type clrType)
    {
        if (typeof(IDictionary<string, object>).IsAssignableFrom(clrType))
        {
            foreach (string propertyName in s_dictionaryPropertyNames)
            {
                entityTypeBuilder.Ignore(propertyName);
            }
        }
    }

    private static void IgnoreRawKeysIfAliased(IConventionEntityTypeBuilder entityTypeBuilder, string pkName, string rkName)
    {
        if (!string.Equals(pkName, ModelInfo.DefaultPartitionKey, StringComparison.Ordinal))
        {
            entityTypeBuilder.Ignore(ModelInfo.DefaultPartitionKey);
        }

        if (!string.Equals(rkName, ModelInfo.DefaultRowKey, StringComparison.Ordinal))
        {
            entityTypeBuilder.Ignore(ModelInfo.DefaultRowKey);
        }
    }

    private static void ConfigureSystemProperties(IConventionEntityTypeBuilder entityTypeBuilder, Type clrType)
    {
        PropertyInfo? etagPropertyInfo = FindProperty(clrType, nameof(ITableEntity.ETag));
        if (etagPropertyInfo is not null)
        {
            IConventionPropertyBuilder? etagProperty = entityTypeBuilder.Property(etagPropertyInfo);
            etagProperty?.IsConcurrencyToken(true);
            etagProperty?.ValueGenerated(ValueGenerated.OnAddOrUpdate);
        }

        PropertyInfo? timestampPropertyInfo = FindProperty(clrType, nameof(ITableEntity.Timestamp));
        if (timestampPropertyInfo is not null)
        {
            IConventionPropertyBuilder? timestampProperty = entityTypeBuilder.Property(timestampPropertyInfo);
            timestampProperty?.ValueGenerated(ValueGenerated.OnAddOrUpdate);
        }
    }

    private static PropertyInfo? FindProperty(Type clrType, string name)
    {
        for (Type? current = clrType; current is not null && current != typeof(object); current = current.BaseType)
        {
            PropertyInfo? property = current.GetProperty(
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.DeclaredOnly);
            if (property is not null)
            {
                return property;
            }
        }

        return null;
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

    private static string? FirstNonWhiteSpace(string? first, string? second, string? third, string? fourth)
    {
        if (!string.IsNullOrWhiteSpace(first))
        {
            return first;
        }

        if (!string.IsNullOrWhiteSpace(second))
        {
            return second;
        }

        if (!string.IsNullOrWhiteSpace(third))
        {
            return third;
        }

        return !string.IsNullOrWhiteSpace(fourth) ? fourth : null;
    }
}
