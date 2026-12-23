using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TableStorage.SourceGenerators.Tests;

public sealed record GeneratorRun(
    Compilation OutputCompilation,
    GeneratorDriverRunResult RunResult,
    ImmutableArray<Diagnostic> GeneratorDiagnostics)
{
    public IEnumerable<(string HintName, string Text)> GeneratedFiles => OutputCompilation.SyntaxTrees
        .Where(tree => !string.IsNullOrEmpty(tree.FilePath))
        .Select(tree => (tree.FilePath, tree.GetText().ToString()));

    public IEnumerable<string> GeneratedSources => GeneratedFiles.Select(file => file.Text);

    public IEnumerable<Diagnostic> CompilationErrors => OutputCompilation.GetDiagnostics()
        .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
}

internal static class GeneratorTestHost
{
    private static readonly string[] s_tableStorageAssemblies = ["TableStorage", "TableStorage.Core", "TableStorage.Blobs"];

    private static readonly CSharpParseOptions s_parseOptions = CSharpParseOptions.Default
        .WithLanguageVersion(LanguageVersion.Latest)
        .WithPreprocessorSymbols("TABLESTORAGE", "TABLESTORAGE_BLOBS");

    public static IIncrementalGenerator[] AllGenerators =>
    [
        new TableSetModelGenerator(),
        new TableContextGenerator(),
        new PolymorphicModelGenerator(),
    ];

    public static ImmutableArray<MetadataReference> CreateReferences(bool includeTableStorage = true)
    {
        string trustedAssemblies = (string?)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") ?? string.Empty;

        return
        [
            .. trustedAssemblies
                .Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
                .Where(path => includeTableStorage || !s_tableStorageAssemblies.Contains(Path.GetFileNameWithoutExtension(path), StringComparer.Ordinal))
                .Select(path => (MetadataReference)MetadataReference.CreateFromFile(path))
        ];
    }

    public static CSharpCompilation CreateCompilation(string source, bool includeTableStorage = true)
    {
        return CSharpCompilation.Create(
            assemblyName: "GeneratorTests",
            syntaxTrees: [CSharpSyntaxTree.ParseText(source, s_parseOptions)],
            references: CreateReferences(includeTableStorage),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
    }

    public static GeneratorRun Run(
        string source,
        IReadOnlyDictionary<string, string>? globalOptions = null,
        bool includeTableStorage = true)
    {
        CSharpCompilation compilation = CreateCompilation(source, includeTableStorage);
        CSharpGeneratorDriver driver = CreateDriver(globalOptions);
        driver.RunGeneratorsAndUpdateCompilation(compilation, out Compilation outputCompilation, out ImmutableArray<Diagnostic> diagnostics);

        return new GeneratorRun(outputCompilation, driver.GetRunResult(), diagnostics);
    }

    public static CSharpGeneratorDriver CreateDriver(
        IReadOnlyDictionary<string, string>? globalOptions = null,
        GeneratorDriverOptions? driverOptions = null)
    {
        TestOptionsProvider provider = new(globalOptions ?? new Dictionary<string, string>());

        return CSharpGeneratorDriver.Create(
            generators: [.. AllGenerators.Select(generator => generator.AsSourceGenerator())],
            additionalTexts: ImmutableArray<AdditionalText>.Empty,
            parseOptions: s_parseOptions,
            optionsProvider: provider,
            driverOptions: driverOptions ?? new GeneratorDriverOptions(default));
    }

    public static string GeneratedText(GeneratorRun run, string fileNameFragment)
    {
        return run.GeneratedFiles
            .Single(file => file.HintName.Contains(fileNameFragment, StringComparison.Ordinal))
            .Text;
    }

    private sealed class TestOptionsProvider(IReadOnlyDictionary<string, string> globals) : AnalyzerConfigOptionsProvider
    {
        private readonly TestOptions _globalOptions = new(globals);

        public override AnalyzerConfigOptions GlobalOptions => _globalOptions;

        public override AnalyzerConfigOptions GetOptions(SyntaxTree tree) => _globalOptions;

        public override AnalyzerConfigOptions GetOptions(AdditionalText textFile) => _globalOptions;
    }

    private sealed class TestOptions(IReadOnlyDictionary<string, string> values) : AnalyzerConfigOptions
    {
        public override bool TryGetValue(string key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? value)
        {
            return values.TryGetValue(key, out value);
        }
    }
}
