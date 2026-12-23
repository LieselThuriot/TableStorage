using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using System.Globalization;
using TableStorage.SourceGenerators.Extractors;
using TableStorage.SourceGenerators.Models;
using TableStorage.SourceGenerators.Utilities;

namespace TableStorage.SourceGenerators.Generators.PolymorphicGeneration;

/// <summary>
/// Extracts storage-agnostic polymorphic metadata from a base class decorated with
/// <c>[TableDerivedType]</c> / <c>[TableDerivedType&lt;T&gt;]</c> and optional <c>[TableDiscriminator]</c>.
/// </summary>
internal static class PolymorphicClassProcessor
{
    public const string TableDerivedTypeAttributeMetadataName = "TableStorage.TableDerivedTypeAttribute";
    public const string GenericTableDerivedTypeAttributeMetadataName = "TableStorage.TableDerivedTypeAttribute`1";
    private const string TableDiscriminatorAttributeFullName = "TableStorage.TableDiscriminatorAttribute";
    private const string TableSetAttributeFullName = "TableStorage.TableSetAttribute";
    private const string TagAttributeFullName = "TableStorage.TagAttribute";
    private const string TableSetPropertyAttributeFullName = "TableStorage.TableSetPropertyAttribute";

    private static readonly DiagnosticDescriptor s_nonPartialBaseClassDescriptor = new(
        id: "TSG002",
        title: "Polymorphic base class is not partial",
        messageFormat: "Base class '{0}' is decorated with [TableDerivedType] but is not declared partial; polymorphic TableSet source generation was skipped",
        category: "TableStorage.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Info,
        isEnabledByDefault: true);

    private static readonly DiagnosticDescriptor s_invalidDerivedTypeDescriptor = new(
        id: "TSG003",
        title: "Invalid [TableDerivedType] target",
        messageFormat: "Type '{0}' specified in [TableDerivedType] on '{1}' does not inherit from '{1}'",
        category: "TableStorage.SourceGenerators",
        defaultSeverity: DiagnosticSeverity.Error,
        isEnabledByDefault: true);

    /// <summary>
    /// Processes a base class declaration into a cacheable <see cref="PolymorphicClassToGenerate"/> model.
    /// </summary>
    public static PolymorphicClassToGenerate? ProcessClassDeclaration(
        Compilation compilation,
        ClassDeclarationSyntax classDeclaration,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        SemanticModel semanticModel = compilation.GetSemanticModel(classDeclaration.SyntaxTree);
        if (semanticModel.GetDeclaredSymbol(classDeclaration, ct) is not INamedTypeSymbol classSymbol)
        {
            return null;
        }

        return ProcessClassSymbol(compilation, classSymbol, classDeclaration.Identifier.GetLocation(), ct);
    }

    /// <summary>
    /// Processes a base class symbol into a cacheable <see cref="PolymorphicClassToGenerate"/> model.
    /// </summary>
    public static PolymorphicClassToGenerate? ProcessClassSymbol(
        Compilation compilation,
        INamedTypeSymbol classSymbol,
        Location? fallbackLocation,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        CompilationCapabilities capabilities = DataExtractor.ExtractCompilationCapabilities(compilation);
        bool isPartial = IsPartialClass(classSymbol, ct);

        List<DiagnosticInfo> diagnostics = [];
        List<PolymorphicDerivedType> derivedTypes = [];
        HashSet<string> seenDerivedTypes = [with(StringComparer.Ordinal)];

        if (!isPartial)
        {
            diagnostics.Add(new DiagnosticInfo(
                s_nonPartialBaseClassDescriptor,
                fallbackLocation ?? classSymbol.Locations.FirstOrDefault(),
                classSymbol.Name));
        }

        (PolymorphicDiscriminatorMode? discriminatorMode, string discriminatorColumn) = ExtractDiscriminator(classSymbol);

        List<string?> derivedPkProxies = [];
        List<string?> derivedRkProxies = [];

        foreach (AttributeData attribute in classSymbol.GetAttributes())
        {
            ct.ThrowIfCancellationRequested();

            if (!TryExtractDerivedTypeAttribute(attribute, out INamedTypeSymbol? derivedSymbol, out object? rawDiscriminator))
            {
                continue;
            }

            if (derivedSymbol is null)
            {
                continue;
            }

            int depth = GetInheritanceDepth(derivedSymbol, classSymbol);
            if (depth <= 0)
            {
                // Only report an error when the base class is partial (opting into source generation).
                // Non-partial base classes may be EF Core-only TPH models validated at runtime.
                if (isPartial)
                {
                    Location? attrLocation = attribute.ApplicationSyntaxReference?.GetSyntax(ct).GetLocation()
                        ?? fallbackLocation
                        ?? classSymbol.Locations.FirstOrDefault();

                    diagnostics.Add(new DiagnosticInfo(
                        s_invalidDerivedTypeDescriptor,
                        attrLocation,
                        derivedSymbol.ToDisplayString(),
                        classSymbol.Name));
                }

                continue;
            }

            string derivedFullName = derivedSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
            if (!seenDerivedTypes.Add(derivedFullName))
            {
                continue;
            }

            string discriminatorValue = rawDiscriminator is not null
                ? Convert.ToString(rawDiscriminator, CultureInfo.InvariantCulture) ?? derivedSymbol.Name
                : derivedSymbol.Name;

            ExtractDerivedTableSetInfo(
                derivedSymbol,
                out bool hasTableSetAttribute,
                out bool supportBlobs,
                out bool disableTables,
                out bool trackChanges,
                out string? pkProxy,
                out string? rkProxy);

            if (hasTableSetAttribute)
            {
                derivedPkProxies.Add(pkProxy);
                derivedRkProxies.Add(rkProxy);
            }

            EquatableArray<string> blobTagProperties = supportBlobs
                ? ExtractDerivedBlobTagProperties(derivedSymbol)
                : new EquatableArray<string>([]);

            derivedTypes.Add(new PolymorphicDerivedType(
                fullTypeName: derivedFullName,
                shortName: derivedSymbol.Name,
                discriminatorValue: discriminatorValue,
                supportBlobs: supportBlobs,
                disableTables: disableTables,
                trackChanges: trackChanges,
                isAbstract: derivedSymbol.IsAbstract,
                hasTableSetAttribute: hasTableSetAttribute,
                inheritanceDepth: depth,
                blobTagProperties: blobTagProperties));
        }

        if (derivedTypes.Count == 0 && diagnostics.Count == 0)
        {
            return null;
        }

        (string? basePkProxy, string? baseRkProxy) = ResolveBaseKeyProxies(classSymbol, derivedPkProxies, derivedRkProxies);

        string ns = classSymbol.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : classSymbol.ContainingNamespace.ToDisplayString();

        string accessibility = classSymbol.DeclaredAccessibility == Accessibility.Public ? "public" : "internal";

        return new PolymorphicClassToGenerate(
            @namespace: ns,
            name: classSymbol.Name,
            fullTypeName: classSymbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat),
            accessibility: accessibility,
            isAbstract: classSymbol.IsAbstract,
            isPartial: isPartial,
            discriminatorMode: discriminatorMode,
            discriminatorColumn: discriminatorColumn,
            partitionKeyProxy: basePkProxy,
            rowKeyProxy: baseRkProxy,
            hasPartitionKeyProperty: HasInstancePropertyInHierarchy(classSymbol, "PartitionKey"),
            hasRowKeyProperty: HasInstancePropertyInHierarchy(classSymbol, "RowKey"),
            hasTimestampProperty: HasInstancePropertyInHierarchy(classSymbol, "Timestamp"),
            hasETagProperty: HasInstancePropertyInHierarchy(classSymbol, "ETag"),
            hasTableStorage: capabilities.HasTables,
            hasBlobStorage: capabilities.HasBlobs,
            derivedTypes: new EquatableArray<PolymorphicDerivedType>([.. derivedTypes]),
            diagnostics: new EquatableArray<DiagnosticInfo>([.. diagnostics]));
    }

    /// <summary>
    /// Checks whether any ancestor of <paramref name="classSymbol"/> is a <c>partial</c> class
    /// decorated with <c>[TableDerivedType]</c> / <c>[TableDerivedType&lt;T&gt;]</c> that has at least one
    /// concrete derived type without <c>DisableTables = true</c>, so that
    /// <c>TableSetModelGenerator</c> avoids re-emitting <c>ITableEntity</c> properties (preventing CS0108).
    /// </summary>
    public static bool HasPolymorphicPartialTableAncestor(INamedTypeSymbol classSymbol, CancellationToken ct)
    {
        INamedTypeSymbol? current = classSymbol.BaseType;
        while (current is not null && current.SpecialType == SpecialType.None)
        {
            ct.ThrowIfCancellationRequested();

            if (IsPartialClass(current, ct))
            {
                foreach (AttributeData attribute in current.GetAttributes())
                {
                    if (!TryExtractDerivedTypeAttribute(attribute, out INamedTypeSymbol? derivedSymbol, out _) ||
                        derivedSymbol is null ||
                        derivedSymbol.IsAbstract)
                    {
                        continue;
                    }

                    ExtractDerivedTableSetInfo(derivedSymbol, out _, out _, out bool disableTables, out _, out _, out _);
                    if (!disableTables)
                    {
                        return true;
                    }
                }
            }

            current = current.BaseType;
        }

        return false;
    }

    /// <summary>
    /// Checks whether any ancestor of <paramref name="classSymbol"/> is a <c>partial</c> class
    /// decorated with <c>[TableDerivedType]</c> / <c>[TableDerivedType&lt;T&gt;]</c> that has at least one
    /// concrete derived type with <c>SupportBlobs = true</c>, so that <c>TableSetModelGenerator</c>
    /// emits <c>new</c> on <c>CreateBlobSet</c> / <c>CreateAppendBlobSet</c> (preventing CS0108/CS0109).
    /// </summary>
    public static bool HasPolymorphicPartialBlobAncestor(INamedTypeSymbol classSymbol, CancellationToken ct)
    {
        INamedTypeSymbol? current = classSymbol.BaseType;
        while (current is not null && current.SpecialType == SpecialType.None)
        {
            ct.ThrowIfCancellationRequested();

            if (IsPartialClass(current, ct))
            {
                foreach (AttributeData attribute in current.GetAttributes())
                {
                    if (!TryExtractDerivedTypeAttribute(attribute, out INamedTypeSymbol? derivedSymbol, out _) ||
                        derivedSymbol is null ||
                        derivedSymbol.IsAbstract)
                    {
                        continue;
                    }

                    ExtractDerivedTableSetInfo(derivedSymbol, out _, out bool supportBlobs, out _, out _, out _, out _);
                    if (supportBlobs)
                    {
                        return true;
                    }
                }
            }

            current = current.BaseType;
        }

        return false;
    }

    private static EquatableArray<string> ExtractDerivedBlobTagProperties(INamedTypeSymbol derivedSymbol)
    {
        List<string> tags = [];
        HashSet<string> seen = [with(StringComparer.Ordinal)];

        INamedTypeSymbol? current = derivedSymbol;
        while (current is not null && current.SpecialType == SpecialType.None)
        {
            foreach (IPropertySymbol prop in current.GetMembers().OfType<IPropertySymbol>())
            {
                if (prop.IsStatic)
                {
                    continue;
                }

                bool hasTag = prop.GetAttributes().Any(static a => a.AttributeClass?.ToDisplayString() == TagAttributeFullName);
                if (hasTag && seen.Add(prop.Name))
                {
                    tags.Add(prop.Name);
                }
            }

            foreach (AttributeData attr in current.GetAttributes())
            {
                if (attr.AttributeClass?.ToDisplayString() != TableSetPropertyAttributeFullName)
                {
                    continue;
                }

                bool isTag = false;
                foreach (KeyValuePair<string, TypedConstant> namedArg in attr.NamedArguments)
                {
                    if (namedArg.Key == "Tag" && namedArg.Value.Value is true)
                    {
                        isTag = true;
                        break;
                    }
                }

                if (isTag && attr.ConstructorArguments.Length > 1 && attr.ConstructorArguments[1].Value is string propName && seen.Add(propName))
                {
                    tags.Add(propName);
                }
            }

            current = current.BaseType;
        }

        return new EquatableArray<string>([.. tags]);
    }

    /// <summary>
    /// Checks whether a class symbol has at least one <c>[TableDerivedType]</c> or <c>[TableDerivedType&lt;T&gt;]</c> attribute.
    /// </summary>
    public static bool HasTableDerivedTypeAttribute(INamedTypeSymbol classSymbol)
    {
        foreach (AttributeData attribute in classSymbol.GetAttributes())
        {
            if (IsTableDerivedTypeAttribute(attribute.AttributeClass))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsTableDerivedTypeAttribute(INamedTypeSymbol? attributeClass)
    {
        if (attributeClass is null)
        {
            return false;
        }

        if (attributeClass.ContainingNamespace?.ToDisplayString() != "TableStorage")
        {
            return false;
        }

        return attributeClass.MetadataName is "TableDerivedTypeAttribute" or "TableDerivedTypeAttribute`1";
    }

    private static bool TryExtractDerivedTypeAttribute(
        AttributeData attribute,
        out INamedTypeSymbol? derivedType,
        out object? rawDiscriminator)
    {
        INamedTypeSymbol? attrClass = attribute.AttributeClass;
        if (!IsTableDerivedTypeAttribute(attrClass))
        {
            derivedType = null;
            rawDiscriminator = null;
            return false;
        }

        if (attrClass!.IsGenericType && attrClass.TypeArguments.Length == 1)
        {
            derivedType = attrClass.TypeArguments[0] as INamedTypeSymbol;
            rawDiscriminator = attribute.ConstructorArguments.Length > 0
                ? attribute.ConstructorArguments[0].Value
                : null;
            return true;
        }

        if (attribute.ConstructorArguments.Length >= 1)
        {
            derivedType = attribute.ConstructorArguments[0].Value as INamedTypeSymbol;
            rawDiscriminator = attribute.ConstructorArguments.Length > 1
                ? attribute.ConstructorArguments[1].Value
                : null;
            return true;
        }

        derivedType = null;
        rawDiscriminator = null;
        return false;
    }

    private static (PolymorphicDiscriminatorMode? Mode, string Column) ExtractDiscriminator(INamedTypeSymbol classSymbol)
    {
        foreach (AttributeData attribute in classSymbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != TableDiscriminatorAttributeFullName)
            {
                continue;
            }

            if (attribute.ConstructorArguments.Length == 1)
            {
                TypedConstant arg = attribute.ConstructorArguments[0];
                if (arg.Value is string customColumn && !string.IsNullOrWhiteSpace(customColumn))
                {
                    return (null, customColumn);
                }

                if (arg.Value is int modeValue)
                {
                    return modeValue switch
                    {
                        1 => (PolymorphicDiscriminatorMode.PartitionKey, "PartitionKey"),
                        2 => (PolymorphicDiscriminatorMode.RowKey, "RowKey"),
                        _ => (PolymorphicDiscriminatorMode.DollarType, "$type")
                    };
                }
            }
        }

        return (PolymorphicDiscriminatorMode.DollarType, "$type");
    }

    private static void ExtractDerivedTableSetInfo(
        INamedTypeSymbol derivedSymbol,
        out bool hasTableSetAttribute,
        out bool supportBlobs,
        out bool disableTables,
        out bool trackChanges,
        out string? partitionKeyProxy,
        out string? rowKeyProxy)
    {
        hasTableSetAttribute = false;
        supportBlobs = false;
        disableTables = false;
        trackChanges = false;
        partitionKeyProxy = null;
        rowKeyProxy = null;

        foreach (AttributeData attribute in derivedSymbol.GetAttributes())
        {
            if (attribute.AttributeClass?.ToDisplayString() != TableSetAttributeFullName)
            {
                continue;
            }

            hasTableSetAttribute = true;

            foreach (KeyValuePair<string, TypedConstant> namedArg in attribute.NamedArguments)
            {
                switch (namedArg.Key)
                {
                    case "SupportBlobs" when namedArg.Value.Value is bool sb:
                        supportBlobs = sb;
                        break;
                    case "DisableTables" when namedArg.Value.Value is bool dt:
                        disableTables = dt;
                        break;
                    case "TrackChanges" when namedArg.Value.Value is bool tc:
                        trackChanges = tc;
                        break;
                    case "PartitionKey" when namedArg.Value.Value is string pk && !string.IsNullOrWhiteSpace(pk):
                        partitionKeyProxy = pk;
                        break;
                    case "RowKey" when namedArg.Value.Value is string rk && !string.IsNullOrWhiteSpace(rk):
                        rowKeyProxy = rk;
                        break;
                }
            }

            break;
        }
    }

    private static (string? PartitionKeyProxy, string? RowKeyProxy) ResolveBaseKeyProxies(
        INamedTypeSymbol baseSymbol,
        List<string?> derivedPkProxies,
        List<string?> derivedRkProxies)
    {
        // Check if the base class itself has [TableSet] proxies
        ExtractDerivedTableSetInfo(baseSymbol, out bool baseHasAttr, out _, out _, out _, out string? pkProxy, out string? rkProxy);

        if (!baseHasAttr || pkProxy is null)
        {
            pkProxy = ResolveConsistentProxy(baseSymbol, derivedPkProxies, "PartitionKey");
        }

        if (!baseHasAttr || rkProxy is null)
        {
            rkProxy = ResolveConsistentProxy(baseSymbol, derivedRkProxies, "RowKey");
        }

        return (pkProxy, rkProxy);
    }

    private static string? ResolveConsistentProxy(INamedTypeSymbol baseSymbol, List<string?> proxies, string defaultKeyName)
    {
        if (proxies.Count == 0)
        {
            return null;
        }

        string? candidate = null;
        foreach (string? proxy in proxies)
        {
            if (string.IsNullOrEmpty(proxy) || proxy == defaultKeyName)
            {
                return null;
            }

            if (candidate is null)
            {
                candidate = proxy;
            }
            else if (candidate != proxy)
            {
                return null;
            }
        }

        return candidate is not null && HasInstancePropertyInHierarchy(baseSymbol, candidate)
            ? candidate
            : null;
    }

    private static int GetInheritanceDepth(INamedTypeSymbol derivedSymbol, INamedTypeSymbol baseSymbol)
    {
        int depth = 0;
        INamedTypeSymbol? current = derivedSymbol.BaseType;
        while (current is not null && current.SpecialType == SpecialType.None)
        {
            depth++;
            if (SymbolEqualityComparer.Default.Equals(current, baseSymbol))
            {
                return depth;
            }

            current = current.BaseType;
        }

        return 0;
    }

    private static bool IsPartialClass(INamedTypeSymbol classSymbol, CancellationToken ct)
    {
        if (classSymbol.DeclaringSyntaxReferences.Length == 0)
        {
            return false;
        }

        foreach (SyntaxReference syntaxRef in classSymbol.DeclaringSyntaxReferences)
        {
            if (syntaxRef.GetSyntax(ct) is not ClassDeclarationSyntax classDecl ||
                !classDecl.Modifiers.Any(SyntaxKind.PartialKeyword))
            {
                return false;
            }
        }

        return true;
    }

    private static bool HasInstancePropertyInHierarchy(INamedTypeSymbol classSymbol, string propertyName)
    {
        INamedTypeSymbol? current = classSymbol;
        while (current is not null && current.SpecialType == SpecialType.None)
        {
            foreach (IPropertySymbol prop in current.GetMembers(propertyName).OfType<IPropertySymbol>())
            {
                if (!prop.IsStatic)
                {
                    return true;
                }
            }

            current = current.BaseType;
        }

        return false;
    }
}
