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

public sealed class TableSetConvention : IEntityTypeAddedConvention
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
        Type clrType = entityType.ClrType;

        TableSetAttributeInfo? attributeInfo = TableSetAttributeInfo.Find(clrType);
        if (attributeInfo is null)
        {
            return;
        }

        if (typeof(IDictionary<string, object>).IsAssignableFrom(clrType))
        {
            foreach (string propertyName in s_dictionaryPropertyNames)
            {
                entityTypeBuilder.Ignore(propertyName);
            }
        }

        string pkName = attributeInfo.EffectivePartitionKey;
        string rkName = attributeInfo.EffectiveRowKey;

        if (!string.Equals(pkName, ModelInfo.DefaultPartitionKey, StringComparison.Ordinal))
        {
            entityTypeBuilder.Ignore(ModelInfo.DefaultPartitionKey);
        }

        if (!string.Equals(rkName, ModelInfo.DefaultRowKey, StringComparison.Ordinal))
        {
            entityTypeBuilder.Ignore(ModelInfo.DefaultRowKey);
        }

        if (entityType.GetStorageKind() is null && !attributeInfo.DisableTables)
        {
            entityType.SetStorageKind(TableStorageAnnotationNames.TableKind, fromDataAnnotation: false);
        }

        entityType.SetPartitionKeyPropertyName(pkName, fromDataAnnotation: false);
        entityType.SetRowKeyPropertyName(rkName, fromDataAnnotation: false);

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

        if (clrType.GetProperty(pkName) is not null && clrType.GetProperty(rkName) is not null)
        {
            entityTypeBuilder.PrimaryKey([pkName, rkName]);
        }

        PropertyInfo? etagPropertyInfo = clrType.GetProperty(nameof(ITableEntity.ETag));
        if (etagPropertyInfo is not null)
        {
            IConventionPropertyBuilder? etagProperty = entityTypeBuilder.Property(etagPropertyInfo);
            etagProperty?.IsConcurrencyToken(true);
            etagProperty?.ValueGenerated(ValueGenerated.OnAddOrUpdate);
        }

        PropertyInfo? timestampPropertyInfo = clrType.GetProperty(nameof(ITableEntity.Timestamp));
        if (timestampPropertyInfo is not null)
        {
            IConventionPropertyBuilder? timestampProperty = entityTypeBuilder.Property(timestampPropertyInfo);
            timestampProperty?.ValueGenerated(ValueGenerated.OnAddOrUpdate);
        }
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
