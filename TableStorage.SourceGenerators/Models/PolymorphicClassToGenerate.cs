using TableStorage.SourceGenerators.Utilities;

namespace TableStorage.SourceGenerators.Models;

/// <summary>
/// Mirrors <c>TableStorage.TableDiscriminatorMode</c> for incremental generator caching
/// without taking a compile-time dependency on <c>TableStorage.Core</c>.
/// </summary>
internal enum PolymorphicDiscriminatorMode
{
    DollarType = 0,
    PartitionKey = 1,
    RowKey = 2
}

/// <summary>
/// Storage-agnostic value-type metadata model for a single derived type registered via
/// <c>[TableDerivedType]</c> or <c>[TableDerivedType&lt;T&gt;]</c>.
/// </summary>
internal readonly struct PolymorphicDerivedType(
    string fullTypeName,
    string shortName,
    string discriminatorValue,
    bool supportBlobs,
    bool disableTables,
    bool trackChanges,
    bool isAbstract,
    bool hasTableSetAttribute,
    int inheritanceDepth,
    EquatableArray<string> blobTagProperties) : IEquatable<PolymorphicDerivedType>
{
    public readonly string FullTypeName = fullTypeName;
    public readonly string ShortName = shortName;
    public readonly string DiscriminatorValue = discriminatorValue;
    public readonly bool SupportBlobs = supportBlobs;
    public readonly bool DisableTables = disableTables;
    public readonly bool TrackChanges = trackChanges;
    public readonly bool IsAbstract = isAbstract;
    public readonly bool HasTableSetAttribute = hasTableSetAttribute;
    public readonly int InheritanceDepth = inheritanceDepth;
    public readonly EquatableArray<string> BlobTagProperties = blobTagProperties;

    public bool Equals(PolymorphicDerivedType other)
    {
        return FullTypeName == other.FullTypeName &&
               ShortName == other.ShortName &&
               DiscriminatorValue == other.DiscriminatorValue &&
               SupportBlobs == other.SupportBlobs &&
               DisableTables == other.DisableTables &&
               TrackChanges == other.TrackChanges &&
               IsAbstract == other.IsAbstract &&
               HasTableSetAttribute == other.HasTableSetAttribute &&
               InheritanceDepth == other.InheritanceDepth &&
               BlobTagProperties.Equals(other.BlobTagProperties);
    }

    public override bool Equals(object? obj)
    {
        return obj is PolymorphicDerivedType other && Equals(other);
    }

    public override int GetHashCode()
    {
        var hashCode = HashCode.Create();
        hashCode.Add(FullTypeName);
        hashCode.Add(ShortName);
        hashCode.Add(DiscriminatorValue);
        hashCode.Add(SupportBlobs);
        hashCode.Add(DisableTables);
        hashCode.Add(TrackChanges);
        hashCode.Add(IsAbstract);
        hashCode.Add(HasTableSetAttribute);
        hashCode.Add(InheritanceDepth);
        hashCode.Add(BlobTagProperties);
        return hashCode.ToHashCode();
    }

    public static bool operator ==(PolymorphicDerivedType left, PolymorphicDerivedType right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(PolymorphicDerivedType left, PolymorphicDerivedType right)
    {
        return !left.Equals(right);
    }
}

/// <summary>
/// Storage-agnostic value-type metadata model for a polymorphic base class decorated with
/// <c>[TableDerivedType]</c> / <c>[TableDerivedType&lt;T&gt;]</c> and optional <c>[TableDiscriminator]</c>.
/// Shared across Table and Blob emitters.
/// </summary>
internal readonly struct PolymorphicClassToGenerate(
    string @namespace,
    string name,
    string fullTypeName,
    string accessibility,
    bool isAbstract,
    bool isPartial,
    PolymorphicDiscriminatorMode? discriminatorMode,
    string discriminatorColumn,
    string? partitionKeyProxy,
    string? rowKeyProxy,
    bool hasPartitionKeyProperty,
    bool hasRowKeyProperty,
    bool hasTimestampProperty,
    bool hasETagProperty,
    bool hasTableStorage,
    bool hasBlobStorage,
    EquatableArray<PolymorphicDerivedType> derivedTypes,
    EquatableArray<DiagnosticInfo> diagnostics) : IEquatable<PolymorphicClassToGenerate>
{
    public readonly string Namespace = @namespace;
    public readonly string Name = name;
    public readonly string FullTypeName = fullTypeName;
    public readonly string Accessibility = accessibility;
    public readonly bool IsAbstract = isAbstract;
    public readonly bool IsPartial = isPartial;
    public readonly PolymorphicDiscriminatorMode? DiscriminatorMode = discriminatorMode;
    public readonly string DiscriminatorColumn = discriminatorColumn;
    public readonly string? PartitionKeyProxy = partitionKeyProxy;
    public readonly string? RowKeyProxy = rowKeyProxy;
    public readonly bool HasPartitionKeyProperty = hasPartitionKeyProperty;
    public readonly bool HasRowKeyProperty = hasRowKeyProperty;
    public readonly bool HasTimestampProperty = hasTimestampProperty;
    public readonly bool HasETagProperty = hasETagProperty;
    public readonly bool HasTableStorage = hasTableStorage;
    public readonly bool HasBlobStorage = hasBlobStorage;
    public readonly EquatableArray<PolymorphicDerivedType> DerivedTypes = derivedTypes;
    public readonly EquatableArray<DiagnosticInfo> Diagnostics = diagnostics;

    public bool Equals(PolymorphicClassToGenerate other)
    {
        return Namespace == other.Namespace &&
               Name == other.Name &&
               FullTypeName == other.FullTypeName &&
               Accessibility == other.Accessibility &&
               IsAbstract == other.IsAbstract &&
               IsPartial == other.IsPartial &&
               DiscriminatorMode == other.DiscriminatorMode &&
               DiscriminatorColumn == other.DiscriminatorColumn &&
               PartitionKeyProxy == other.PartitionKeyProxy &&
               RowKeyProxy == other.RowKeyProxy &&
               HasPartitionKeyProperty == other.HasPartitionKeyProperty &&
               HasRowKeyProperty == other.HasRowKeyProperty &&
               HasTimestampProperty == other.HasTimestampProperty &&
               HasETagProperty == other.HasETagProperty &&
               HasTableStorage == other.HasTableStorage &&
               HasBlobStorage == other.HasBlobStorage &&
               DerivedTypes.Equals(other.DerivedTypes) &&
               Diagnostics.Equals(other.Diagnostics);
    }

    public override bool Equals(object? obj)
    {
        return obj is PolymorphicClassToGenerate other && Equals(other);
    }

    public override int GetHashCode()
    {
        var hashCode = HashCode.Create();
        hashCode.Add(Namespace);
        hashCode.Add(Name);
        hashCode.Add(FullTypeName);
        hashCode.Add(Accessibility);
        hashCode.Add(IsAbstract);
        hashCode.Add(IsPartial);
        hashCode.Add(DiscriminatorMode);
        hashCode.Add(DiscriminatorColumn);
        hashCode.Add(PartitionKeyProxy);
        hashCode.Add(RowKeyProxy);
        hashCode.Add(HasPartitionKeyProperty);
        hashCode.Add(HasRowKeyProperty);
        hashCode.Add(HasTimestampProperty);
        hashCode.Add(HasETagProperty);
        hashCode.Add(HasTableStorage);
        hashCode.Add(HasBlobStorage);
        hashCode.Add(DerivedTypes);
        hashCode.Add(Diagnostics);
        return hashCode.ToHashCode();
    }

    public static bool operator ==(PolymorphicClassToGenerate left, PolymorphicClassToGenerate right)
    {
        return left.Equals(right);
    }

    public static bool operator !=(PolymorphicClassToGenerate left, PolymorphicClassToGenerate right)
    {
        return !left.Equals(right);
    }
}
