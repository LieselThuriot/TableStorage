using System.Reflection;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.EntityFrameworkCore.Metadata.Conventions.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore.Infrastructure.Internal;
using TableStorage.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore.Metadata.Internal;

namespace TableStorage.Blobs.EntityFrameworkCore.Metadata.Conventions;

public sealed class BlobTagConvention : IEntityTypeAddedConvention, IEntityTypeBaseTypeChangedConvention
{
    private sealed record DbSetEntry(string Name, PropertyInfo? Property);

    private const string TagAttributeFullName = "TableStorage.TagAttribute";
    private const string TableSetPropertyAttributeFullName = "TableStorage.TableSetPropertyAttribute";
    private const string TagArgumentName = "Tag";

    private readonly Dictionary<Type, DbSetEntry?> _sets;
    private readonly bool _isBlobOnlyContext;

    public BlobTagConvention(
        ProviderConventionSetBuilderDependencies dependencies,
        IDbContextOptions contextOptions)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        ArgumentNullException.ThrowIfNull(contextOptions);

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

#pragma warning disable EF1001 // Internal options extensions shared between TableStorage.EntityFrameworkCore and TableStorage.Blobs.EntityFrameworkCore.
        BlobStorageOptionsExtension? blobExtension = contextOptions.FindExtension<BlobStorageOptionsExtension>();
        TableStorageOptionsExtension? tableExtension = contextOptions.FindExtension<TableStorageOptionsExtension>();
        _isBlobOnlyContext = blobExtension is not null && tableExtension is not { IsTableStorageExplicitlyConfigured: true };
#pragma warning restore EF1001
    }

    public void ProcessEntityTypeAdded(
        IConventionEntityTypeBuilder entityTypeBuilder,
        IConventionContext<IConventionEntityTypeBuilder> context)
    {
        ArgumentNullException.ThrowIfNull(entityTypeBuilder);

        IConventionEntityType entityType = entityTypeBuilder.Metadata;
        Type clrType = entityType.ClrType;

#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore metadata helper shared with the companion Blobs provider.
        TableSetAttributeInfo? attributeInfo = TableSetAttributeInfo.Find(clrType);
        bool isAbstractHierarchyCandidate = clrType.IsAbstract;

        if (attributeInfo is null && !isAbstractHierarchyCandidate)
        {
            return;
        }

        DbSetEntry? dbSetEntry = _sets.GetValueOrDefault(clrType);
        PropertyInfo? dbSetProperty = dbSetEntry?.Property;

        BlobContainerAttribute? propertyBlob = dbSetProperty?.GetCustomAttribute<BlobContainerAttribute>(inherit: true);
        AppendBlobContainerAttribute? propertyAppendBlob = dbSetProperty?.GetCustomAttribute<AppendBlobContainerAttribute>(inherit: true);
        if (propertyBlob is not null && propertyAppendBlob is not null)
        {
            throw new InvalidOperationException(
                $"Cannot specify both [{nameof(BlobContainerAttribute)}] and [{nameof(AppendBlobContainerAttribute)}] on DbSet property '{dbSetProperty!.DeclaringType?.Name}.{dbSetProperty.Name}'.");
        }

        BlobContainerAttribute? classBlob = clrType.GetCustomAttribute<BlobContainerAttribute>(inherit: true);
        AppendBlobContainerAttribute? classAppendBlob = clrType.GetCustomAttribute<AppendBlobContainerAttribute>(inherit: true);
        if (classBlob is not null && classAppendBlob is not null)
        {
            throw new InvalidOperationException(
                $"Cannot specify both [{nameof(BlobContainerAttribute)}] and [{nameof(AppendBlobContainerAttribute)}] on entity type '{entityType.DisplayName()}'.");
        }

        bool hasPropertyTableStorage = dbSetProperty?.GetCustomAttribute<TableStorageAttribute>(inherit: true) is not null;

        string? attributedKind = null;
        string? attributedName = null;

        if (propertyBlob is not null)
        {
            attributedKind = TableStorageAnnotationNames.BlobKind;
            attributedName = FirstNonWhiteSpace(propertyBlob.Name, classBlob?.Name, classAppendBlob?.Name);
        }
        else if (propertyAppendBlob is not null)
        {
            attributedKind = TableStorageAnnotationNames.AppendBlobKind;
            attributedName = FirstNonWhiteSpace(propertyAppendBlob.Name, classAppendBlob?.Name, classBlob?.Name);
        }
        else if (!hasPropertyTableStorage && classBlob is not null)
        {
            attributedKind = TableStorageAnnotationNames.BlobKind;
            attributedName = FirstNonWhiteSpace(classBlob.Name, null, null);
        }
        else if (!hasPropertyTableStorage && classAppendBlob is not null)
        {
            attributedKind = TableStorageAnnotationNames.AppendBlobKind;
            attributedName = FirstNonWhiteSpace(classAppendBlob.Name, null, null);
        }

        if (attributedKind is not null)
        {
            entityType.SetStorageKind(attributedKind, fromDataAnnotation: true);

            if (attributedName is not null)
            {
                entityType.SetBlobContainerName(attributedName, fromDataAnnotation: true);
            }
            else
            {
                string defaultContainerName = (dbSetEntry?.Name ?? entityType.ShortName()).ToLowerInvariant();
                entityType.SetBlobContainerName(defaultContainerName, fromDataAnnotation: false);
            }
        }
        else if (attributeInfo is not null && attributeInfo.SupportBlobs && (attributeInfo.DisableTables || _isBlobOnlyContext))
        {
            if (entityType.BaseType is null)
            {
                entityType.SetStorageKind(TableStorageAnnotationNames.BlobKind, fromDataAnnotation: false);
            }
            else
            {
                ConfigureHierarchyRootBlobKind(entityType.GetRootType());
            }
        }
#pragma warning restore EF1001

        foreach (PropertyInfo tagProperty in GetTagProperties(clrType))
        {
            IConventionPropertyBuilder? propertyBuilder = entityTypeBuilder.Property(tagProperty);
            propertyBuilder?.HasAnnotation(TableStorageAnnotationNames.IsBlobTag, true);
        }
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
        IConventionAnnotation? containerAnnotation = entityType.FindAnnotation(TableStorageAnnotationNames.BlobContainerName);
        if (containerAnnotation is not null && containerAnnotation.GetConfigurationSource() == ConfigurationSource.Convention)
        {
            entityType.RemoveAnnotation(TableStorageAnnotationNames.BlobContainerName);
        }

#pragma warning disable EF1001 // Internal TableStorage.EntityFrameworkCore metadata helper shared with the companion Blobs provider.
        TableSetAttributeInfo? attributeInfo = TableSetAttributeInfo.Find(entityType.ClrType);
        if (attributeInfo is not null && attributeInfo.SupportBlobs && (attributeInfo.DisableTables || _isBlobOnlyContext))
        {
            ConfigureHierarchyRootBlobKind(entityType.GetRootType());
        }
#pragma warning restore EF1001
    }

    private static void ConfigureHierarchyRootBlobKind(IConventionEntityType rootType)
    {
        if (rootType.GetStorageKind() is null)
        {
            rootType.SetStorageKind(TableStorageAnnotationNames.BlobKind, fromDataAnnotation: false);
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

    private static string? FirstNonWhiteSpace(string? first, string? second, string? third)
    {
        if (!string.IsNullOrWhiteSpace(first))
        {
            return first;
        }

        if (!string.IsNullOrWhiteSpace(second))
        {
            return second;
        }

        return !string.IsNullOrWhiteSpace(third) ? third : null;
    }

    private static IEnumerable<PropertyInfo> GetTagProperties(Type clrType)
    {
        foreach (PropertyInfo property in clrType.GetProperties())
        {
            if (property.GetCustomAttributes(inherit: false).Any(static attribute => string.Equals(attribute.GetType().FullName, TagAttributeFullName, StringComparison.Ordinal)))
            {
                yield return property;
            }
        }

        foreach (CustomAttributeData attributeData in CustomAttributeData.GetCustomAttributes(clrType))
        {
            if (!string.Equals(attributeData.AttributeType.FullName, TableSetPropertyAttributeFullName, StringComparison.Ordinal))
            {
                continue;
            }

            bool isTag = attributeData.NamedArguments.Any(static argument =>
                string.Equals(argument.MemberName, TagArgumentName, StringComparison.Ordinal) && argument.TypedValue.Value is true);

            if (isTag
                && attributeData.ConstructorArguments.Count > 1
                && attributeData.ConstructorArguments[1].Value is string name
                && clrType.GetProperty(name) is PropertyInfo namedProperty)
            {
                yield return namedProperty;
            }
        }
    }
}
