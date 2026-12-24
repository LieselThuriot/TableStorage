using System.Linq.Expressions;
using System.Reflection;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TableStorage.EntityFrameworkCore.Migrations.Operations;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Migrations;

/// <summary>
/// Azure Table Storage migration operations for <see cref="StorageMigrationBuilder"/>.
/// </summary>
public static class TableStorageMigrationBuilderExtensions
{
    public static StorageMigrationBuilder CreateTable(this StorageMigrationBuilder builder, string tableName)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new CreateTableOperation(tableName));
    }

    public static StorageMigrationBuilder CreateTable<TEntity>(this StorageMigrationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new CreateTableOperation(entityType.GetTableName()));
    }

    public static StorageMigrationBuilder CreateTablesForModel(this StorageMigrationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
        List<string> tableNames = [];

        foreach (IEntityType entityType in builder.Model.GetEntityTypes())
        {
            if (!TableStorageEntityTypeValidator.Instance.CanHandle(entityType))
            {
                continue;
            }

            string tableName = entityType.GetTableName();
            if (seen.Add(tableName))
            {
                tableNames.Add(tableName);
            }
        }

        tableNames.Sort(StringComparer.Ordinal);

        foreach (string tableName in tableNames)
        {
            _ = builder.AddOperation(new CreateTableOperation(tableName));
        }

        return builder;
    }

    public static StorageMigrationBuilder DeleteTable(this StorageMigrationBuilder builder, string tableName)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new DeleteTableOperation(tableName));
    }

    public static StorageMigrationBuilder DeleteTable<TEntity>(this StorageMigrationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new DeleteTableOperation(entityType.GetTableName()));
    }

    /// <remarks>
    /// Azure Table Storage has no native table copy API, so this copies every entity client-side.
    /// It is best suited for small-to-medium tables; use AzCopy or an offline job for large datasets.
    /// </remarks>
    public static StorageMigrationBuilder CopyTable(
        this StorageMigrationBuilder builder,
        string sourceTableName,
        string targetTableName,
        bool overwrite = false)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new CopyTableOperation(sourceTableName, targetTableName, overwrite));
    }

    /// <remarks>
    /// Azure Table Storage has no native rename API, so this copies every entity to the new table before deleting the old one.
    /// It is best suited for small-to-medium tables; use AzCopy or an offline job for large datasets.
    /// </remarks>
    public static StorageMigrationBuilder RenameTable(
        this StorageMigrationBuilder builder,
        string oldTableName,
        string newTableName)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new RenameTableOperation(oldTableName, newTableName));
    }

    public static StorageMigrationBuilder AddEntityProperty(
        this StorageMigrationBuilder builder,
        string tableName,
        string propertyName,
        object? defaultValue,
        bool overwriteExisting = false,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new AddEntityPropertyOperation(tableName, propertyName, defaultValue, overwriteExisting, filter));
    }

    public static StorageMigrationBuilder AddProperty<TEntity, TProperty>(
        this StorageMigrationBuilder builder,
        Expression<Func<TEntity, TProperty>> propertyExpression,
        TProperty defaultValue,
        bool overwriteExisting = false,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(propertyExpression);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        string memberName = ExtractPropertyName(propertyExpression);
        IProperty property = entityType.FindProperty(memberName)
            ?? throw new InvalidOperationException(
                $"The property '{memberName}' was not found on entity type '{entityType.DisplayName()}'.");

        object? convertedDefaultValue = ConvertPropertyValue(defaultValue, property);
        return builder.AddOperation(
            new AddEntityPropertyOperation(entityType.GetTableName(), property.Name, convertedDefaultValue, overwriteExisting, filter));
    }

    public static StorageMigrationBuilder RenameEntityProperty(
        this StorageMigrationBuilder builder,
        string tableName,
        string oldPropertyName,
        string newPropertyName,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new RenameEntityPropertyOperation(tableName, oldPropertyName, newPropertyName, filter));
    }

    public static StorageMigrationBuilder RenameProperty<TEntity>(
        this StorageMigrationBuilder builder,
        string oldPropertyName,
        Expression<Func<TEntity, object?>> newPropertyExpression,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(newPropertyExpression);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        string memberName = ExtractPropertyName(newPropertyExpression);
        IProperty property = entityType.FindProperty(memberName)
            ?? throw new InvalidOperationException(
                $"The property '{memberName}' was not found on entity type '{entityType.DisplayName()}'.");

        return builder.AddOperation(new RenameEntityPropertyOperation(entityType.GetTableName(), oldPropertyName, property.Name, filter));
    }

    public static StorageMigrationBuilder RenameProperty<TEntity>(
        this StorageMigrationBuilder builder,
        string oldPropertyName,
        string newPropertyName,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new RenameEntityPropertyOperation(entityType.GetTableName(), oldPropertyName, newPropertyName, filter));
    }

    public static StorageMigrationBuilder RemoveEntityProperty(
        this StorageMigrationBuilder builder,
        string tableName,
        string propertyName,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new RemoveEntityPropertyOperation(tableName, propertyName, filter));
    }

    public static StorageMigrationBuilder RemoveProperty<TEntity>(
        this StorageMigrationBuilder builder,
        string propertyName,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new RemoveEntityPropertyOperation(entityType.GetTableName(), propertyName, filter));
    }

    public static StorageMigrationBuilder RemoveProperty<TEntity>(
        this StorageMigrationBuilder builder,
        Expression<Func<TEntity, object?>> propertyExpression,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(propertyExpression);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        string memberName = ExtractPropertyName(propertyExpression);
        string propertyName = entityType.FindProperty(memberName)?.Name ?? memberName;

        return builder.AddOperation(new RemoveEntityPropertyOperation(entityType.GetTableName(), propertyName, filter));
    }

    public static StorageMigrationBuilder TransformEntities(
        this StorageMigrationBuilder builder,
        string tableName,
        Func<TableEntity, TableEntity?> transform,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        return builder.AddOperation(new TransformEntitiesOperation(tableName, transform, filter));
    }

    public static StorageMigrationBuilder TransformEntities<TEntity>(
        this StorageMigrationBuilder builder,
        Func<TableEntity, TableEntity?> transform,
        string? filter = null)
    {
        ArgumentNullException.ThrowIfNull(builder);

        IEntityType entityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        return builder.AddOperation(new TransformEntitiesOperation(entityType.GetTableName(), transform, filter));
    }

    public static StorageMigrationBuilder SeedEntities(
        this StorageMigrationBuilder builder,
        string tableName,
        IEnumerable<TableEntity> entities,
        bool upsert = true)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(entities);

        List<TableEntity> materialized = [.. entities];
        return builder.AddOperation(new SeedEntitiesOperation(tableName, materialized, upsert));
    }

    public static StorageMigrationBuilder Seed<TEntity>(
        this StorageMigrationBuilder builder,
        IEnumerable<TEntity> entities,
        bool upsert = true)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(entities);

        IEntityType declaredEntityType = ResolveTableEntityType(builder.Model, typeof(TEntity));
        string tableName = declaredEntityType.GetTableName();
        List<TableEntity> tableEntities = [];

        foreach (TEntity entity in entities)
        {
            if (entity is null)
            {
                throw new ArgumentException("Entities collection cannot contain null elements.", nameof(entities));
            }

            IEntityType concreteEntityType = builder.Model.FindEntityType(entity.GetType()) ?? declaredEntityType;
            tableEntities.Add(ConvertToTableEntity(entity, concreteEntityType));
        }

        return builder.AddOperation(new SeedEntitiesOperation(tableName, tableEntities, upsert));
    }

    private static IEntityType ResolveTableEntityType(IModel model, Type clrType)
    {
        IEntityType entityType = model.FindEntityType(clrType)
            ?? throw new InvalidOperationException(
                $"The entity type '{clrType.Name}' was not found in the current EF Core model.");

        if (!TableStorageEntityTypeValidator.Instance.CanHandle(entityType))
        {
            throw new InvalidOperationException(
                $"The entity type '{entityType.DisplayName()}' is configured with storage kind '{entityType.GetStorageKind()}' and is not an Azure Table Storage entity.");
        }

        return entityType;
    }

    private static string ExtractPropertyName(LambdaExpression propertyExpression)
    {
        Expression body = propertyExpression.Body;
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        if (body is MemberExpression { Member: PropertyInfo propertyInfo, Expression: ParameterExpression memberOwner }
            && propertyExpression.Parameters.Count == 1
            && memberOwner == propertyExpression.Parameters[0])
        {
            return propertyInfo.Name;
        }

        throw new ArgumentException(
            $"The expression '{propertyExpression}' is not a valid direct property access expression.",
            nameof(propertyExpression));
    }

    private static TableEntity ConvertToTableEntity(object entity, IEntityType entityType)
    {
        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();
        IProperty? discriminatorProperty = entityType.FindDiscriminatorProperty();

        IProperty pkProperty = entityType.FindProperty(pkPropName)
            ?? throw new InvalidOperationException(
                $"Partition key property '{pkPropName}' was not found on entity type '{entityType.DisplayName()}'.");
        IProperty rkProperty = entityType.FindProperty(rkPropName)
            ?? throw new InvalidOperationException(
                $"Row key property '{rkPropName}' was not found on entity type '{entityType.DisplayName()}'.");

        object? rawPk = GetPropertyValue(entity, entityType, pkProperty, discriminatorProperty);
        object? rawRk = GetPropertyValue(entity, entityType, rkProperty, discriminatorProperty);

        string pk = ConvertPropertyValue(rawPk, pkProperty) as string
            ?? throw new InvalidOperationException(
                $"Partition key property '{pkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");
        string rk = ConvertPropertyValue(rawRk, rkProperty) as string
            ?? throw new InvalidOperationException(
                $"Row key property '{rkPropName}' on entity type '{entityType.DisplayName()}' must have a non-null string value.");

        TableEntity tableEntity = new(pk, rk);

        foreach (IProperty property in entityType.GetProperties())
        {
            if (IsSystemOrKeyProperty(property.Name, pkPropName, rkPropName))
            {
                continue;
            }

            object? currentValue = GetPropertyValue(entity, entityType, property, discriminatorProperty);
            object? value = ConvertPropertyValue(currentValue, property);
            if (value is not null)
            {
                tableEntity[property.Name] = value;
            }
        }

        return tableEntity;
    }

    private static object? GetPropertyValue(
        object entity,
        IEntityType entityType,
        IProperty property,
        IProperty? discriminatorProperty)
    {
        object? value = null;
        if (property.PropertyInfo is { } propertyInfo)
        {
            value = propertyInfo.GetValue(entity);
        }
        else if (property.FieldInfo is { } fieldInfo)
        {
            value = fieldInfo.GetValue(entity);
        }

        if (value is null && ReferenceEquals(property, discriminatorProperty))
        {
            value = entityType.GetDiscriminatorValue();
        }

        return value;
    }

    private static bool IsSystemOrKeyProperty(string propertyName, string pkPropName, string rkPropName)
        => string.Equals(propertyName, pkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, rkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.RowKey), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.ETag), StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.Timestamp), StringComparison.Ordinal);

    private static object? ConvertPropertyValue(object? value, IProperty property)
    {
        ValueConverter? converter = property.GetValueConverter() ?? property.FindTypeMapping()?.Converter;
        if (converter is null)
        {
            return value;
        }

        return value is null && !converter.ConvertsNulls
            ? null
            : converter.ConvertToProvider(value);
    }
}