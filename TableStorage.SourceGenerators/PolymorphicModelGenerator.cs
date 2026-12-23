using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using System.Collections.Immutable;
using System.Text;
using TableStorage.SourceGenerators.Generators.PolymorphicGeneration;
using TableStorage.SourceGenerators.Models;
using TableStorage.SourceGenerators.Utilities;

namespace TableStorage.SourceGenerators;

/// <summary>
/// Incremental source generator for polymorphic base classes decorated with
/// <c>[TableDerivedType]</c> / <c>[TableDerivedType&lt;T&gt;]</c> and optional <c>[TableDiscriminator]</c>.
/// Extracts storage-agnostic metadata once per base class and delegates emission to storage-specific emitters.
/// </summary>
[Generator]
public sealed class PolymorphicModelGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        IncrementalValuesProvider<PolymorphicClassToGenerate> nonGenericModels = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                PolymorphicClassProcessor.TableDerivedTypeAttributeMetadataName,
                predicate: static (node, _) => node is ClassDeclarationSyntax classSyntax && classSyntax.AttributeLists.Count > 0,
                transform: static (ctx, ct) => ExtractPolymorphicClass(ctx, ct))
            .Where(static info => info.HasValue)
            .Select(static (info, _) => info!.Value)
            .WithTrackingName("Polymorphic.NonGenericClasses");

        IncrementalValuesProvider<PolymorphicClassToGenerate> genericModels = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                PolymorphicClassProcessor.GenericTableDerivedTypeAttributeMetadataName,
                predicate: static (node, _) => node is ClassDeclarationSyntax classSyntax && classSyntax.AttributeLists.Count > 0,
                transform: static (ctx, ct) => ExtractPolymorphicClass(ctx, ct))
            .Where(static info => info.HasValue)
            .Select(static (info, _) => info!.Value)
            .WithTrackingName("Polymorphic.GenericClasses");

        IncrementalValueProvider<EquatableArray<PolymorphicClassToGenerate>> combinedModels = nonGenericModels
            .Collect()
            .Combine(genericModels.Collect())
            .Select(static (pair, _) => DeduplicateModels(pair.Left, pair.Right))
            .WithTrackingName("Polymorphic.CombinedModels");

        context.RegisterSourceOutput(
            combinedModels,
            static (spc, models) => ExecuteGeneration(models, spc));
    }

    private static PolymorphicClassToGenerate? ExtractPolymorphicClass(
        GeneratorAttributeSyntaxContext context,
        CancellationToken cancellationToken)
    {
        if (context.TargetNode is not ClassDeclarationSyntax classDeclaration)
        {
            return null;
        }

        return PolymorphicClassProcessor.ProcessClassDeclaration(
            context.SemanticModel.Compilation,
            classDeclaration,
            cancellationToken);
    }

    private static EquatableArray<PolymorphicClassToGenerate> DeduplicateModels(
        ImmutableArray<PolymorphicClassToGenerate> nonGeneric,
        ImmutableArray<PolymorphicClassToGenerate> generic)
    {
        if (nonGeneric.IsEmpty && generic.IsEmpty)
        {
            return new EquatableArray<PolymorphicClassToGenerate>([]);
        }

        List<PolymorphicClassToGenerate> result = [with(nonGeneric.Length + generic.Length)];
        HashSet<string> seen = [with(StringComparer.Ordinal)];

        foreach (PolymorphicClassToGenerate model in nonGeneric)
        {
            if (seen.Add(model.FullTypeName))
            {
                result.Add(model);
            }
        }

        foreach (PolymorphicClassToGenerate model in generic)
        {
            if (seen.Add(model.FullTypeName))
            {
                result.Add(model);
            }
        }

        return new EquatableArray<PolymorphicClassToGenerate>([.. result]);
    }

    private static void ExecuteGeneration(
        EquatableArray<PolymorphicClassToGenerate> models,
        SourceProductionContext context)
    {
        if (models.IsEmpty)
        {
            return;
        }

        foreach (PolymorphicClassToGenerate model in models)
        {
            foreach (DiagnosticInfo diagnostic in model.Diagnostics)
            {
                context.ReportDiagnostic(diagnostic.CreateDiagnostic());
            }

            (string FileName, string Source)? tableOutput = PolymorphicTableEmitter.Emit(model);
            if (tableOutput.HasValue)
            {
                context.AddSource($"{tableOutput.Value.FileName}.g.cs", SourceText.From(tableOutput.Value.Source, Encoding.UTF8));
            }

            (string FileName, string Source)? blobOutput = PolymorphicBlobEmitter.Emit(model);
            if (blobOutput.HasValue)
            {
                context.AddSource($"{blobOutput.Value.FileName}.g.cs", SourceText.From(blobOutput.Value.Source, Encoding.UTF8));
            }
        }
    }
}
