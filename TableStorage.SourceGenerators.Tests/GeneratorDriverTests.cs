using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace TableStorage.SourceGenerators.Tests;

public sealed class TableSetModelGeneratorDriverTests
{
    private const string TableSetSource = """
        global using System;
        global using System.Text.Json;
        global using System.Text.Json.Serialization;
        global using System.Text.Json.Serialization.Metadata;
        global using TableStorage;

        namespace Sample.Models;

        public enum Color { Red, Green }

        public abstract class OwnedBase
        {
            public string Owner { get; set; } = string.Empty;
            public string Name { get; set; } = string.Empty;
        }

        public abstract class KeyedBase
        {
            public string PartitionKey { get; set; } = string.Empty;
            public string RowKey { get; set; } = string.Empty;
        }

        [TableSet(PartitionKey = nameof(Owner), RowKey = nameof(Name), TrackChanges = true, SupportBlobs = true)]
        [TableSetProperty(typeof(int), "Views")]
        [TableSetProperty(typeof(Color?), "Shade")]
        public partial class CustomKeyed : OwnedBase
        {
            [Tag]
            public string Tenant { get; set; } = string.Empty;

            public partial string? Title { get; set; }
            public Color Kind { get; set; }
            public Color? OptionalKind { get; set; }
            public Guid Correlation { get; set; }
        }

        [TableSet(DisableTables = true, SupportBlobs = true)]
        public partial class BlobOnlyModel
        {
            public string? Payload { get; set; }
        }

        [TableSet(TrackChanges = true)]
        public partial class DerivedFromKeyed : KeyedBase
        {
            public partial int Counter { get; set; }
        }

        public sealed class SampleJsonContext : JsonSerializerContext
        {
            public static SampleJsonContext Default { get; } = new();

            private SampleJsonContext() : base(null) { }

            protected override JsonSerializerOptions? GeneratedSerializerOptions => null;

            public override JsonTypeInfo? GetTypeInfo(Type type) => null;
        }
        """;

    [Fact]
    public void TableSetModels_ProduceNoGeneratorDiagnostics()
    {
        GeneratorRun run = GeneratorTestHost.Run(TableSetSource);

        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void TableSetModels_CompileWithoutErrors()
    {
        GeneratorRun run = GeneratorTestHost.Run(TableSetSource);

        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void TableSetModels_EmitModelInfoProviderWithCustomKeys()
    {
        GeneratorRun run = GeneratorTestHost.Run(TableSetSource);

        string modelInfo = GeneratorTestHost.GeneratedText(run, "TableStorage.ModelInfoProvider");

        Assert.Contains("typeof(global::Sample.Models.CustomKeyed)", modelInfo);
        Assert.Contains("\"Owner\"", modelInfo);
        Assert.Contains("\"Name\"", modelInfo);
    }

    [Fact]
    public void TableSetModels_UseBaseClassKeysWithoutProxies()
    {
        GeneratorRun run = GeneratorTestHost.Run(TableSetSource);

        string modelInfo = GeneratorTestHost.GeneratedText(run, "TableStorage.ModelInfoProvider");

        Assert.Contains("typeof(global::Sample.Models.DerivedFromKeyed)", modelInfo);
        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void TableSetModels_EmitPublishAotSerializerContext()
    {
        Dictionary<string, string> options = new()
        {
            ["build_property.PublishAot"] = "true",
            ["build_property.TableStorageSerializerContext"] = "Sample.Models.SampleJsonContext",
        };

        GeneratorRun run = GeneratorTestHost.Run(TableSetSource, options);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains(run.GeneratedSources, source => source.Contains("SampleJsonContext", StringComparison.Ordinal));
    }
}

public sealed class TableContextGeneratorDriverTests
{
    private const string ContextSource = """
        global using System.Text.Json;
        global using TableStorage;

        namespace Sample.Contexts;

        [TableSet(SupportBlobs = true)]
        public partial class Item
        {
        }

        [TableContext]
        public partial class TableOnlyContext
        {
            public TableSet<Item> Items { get; set; }
        }

        [TableContext]
        public partial class BlobOnlyContext
        {
            public BlobSet<Item> Blobs { get; set; }
        }

        [TableContext]
        public partial class MixedContext
        {
            public TableSet<Item> Items { get; set; }
            public BlobSet<Item> Blobs { get; set; }
            public AppendBlobSet<Item> AppendBlobs { get; set; }
        }
        """;

    [Fact]
    public void TableContexts_ProduceNoGeneratorDiagnostics()
    {
        GeneratorRun run = GeneratorTestHost.Run(ContextSource);

        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void TableContexts_CompileWithoutErrors()
    {
        GeneratorRun run = GeneratorTestHost.Run(ContextSource);

        Assert.Empty(run.CompilationErrors);
    }

    [Theory]
    [InlineData("TableOnlyContext")]
    [InlineData("BlobOnlyContext")]
    [InlineData("MixedContext")]
    public void TableContexts_EmitServiceCollectionOverloads(string contextName)
    {
        GeneratorRun run = GeneratorTestHost.Run(ContextSource);

        string generated = string.Join(Environment.NewLine, run.GeneratedSources);

        Assert.Contains($"Add{contextName}(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, string connectionString", generated);
        Assert.Contains($"Add{contextName}(this global::Microsoft.Extensions.DependencyInjection.IServiceCollection services, global::System.Action<global::TableStorage.", generated);
    }

    [Fact]
    public void TableContexts_MixedCapabilitiesReferenceBlobAndTableSets()
    {
        GeneratorRun run = GeneratorTestHost.Run(ContextSource);

        string generated = string.Join(Environment.NewLine, run.GeneratedSources);

        Assert.Contains("Items", generated);
        Assert.Contains("Blobs", generated);
        Assert.Contains("AppendBlobs", generated);
    }
}

public sealed class PolymorphicModelGeneratorDriverTests
{
    private const string PolymorphicSource = """
        global using System.Text.Json;
        global using TableStorage;

        namespace Sample.Polymorphism;

        public abstract class KeyedAnimalBase
        {
            public string PartitionKey { get; set; } = string.Empty;
            public string RowKey { get; set; } = string.Empty;
        }

        [TableDiscriminator(TableDiscriminatorMode.RowKey)]
        [TableDerivedType<PolyCat>("cat")]
        [TableDerivedType(typeof(PolyDog), "dog")]
        public abstract partial class PolyAnimal : KeyedAnimalBase
        {
        }

        [TableSet]
        public partial class PolyCat : PolyAnimal
        {
            public int Lives { get; set; }
        }

        [TableSet]
        public partial class PolyDog : PolyAnimal
        {
            public string? Breed { get; set; }
        }
        """;

    private const string PartitionKeyModeSource = """
        global using System.Text.Json;
        global using TableStorage;

        namespace Sample.Polymorphism;

        [TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
        [TableDerivedType<PropCar>("car")]
        [TableDerivedType<PropBike>("bike")]
        public abstract partial class PropVehicle
        {
            public string PartitionKey { get; set; } = string.Empty;
            public string RowKey { get; set; } = string.Empty;
        }

        [TableSet(SupportBlobs = true)]
        public partial class PropCar : PropVehicle
        {
            public int Doors { get; set; }
        }

        [TableSet(SupportBlobs = true)]
        public partial class PropBike : PropVehicle
        {
            public bool HasBasket { get; set; }
        }
        """;

    private const string DedupSource = """
        global using System.Text.Json;
        global using TableStorage;

        namespace Sample.Polymorphism;

        [TableDerivedType(typeof(DedupCat), "cat")]
        [TableDerivedType<DedupDog>("dog")]
        [TableDerivedType<DedupCat>("cat")]
        public abstract partial class DedupBase
        {
            public string PartitionKey { get; set; } = string.Empty;
            public string RowKey { get; set; } = string.Empty;
        }

        [TableSet]
        public partial class DedupCat : DedupBase
        {
        }

        [TableSet]
        public partial class DedupDog : DedupBase
        {
        }
        """;

    [Fact]
    public void PolymorphicRowKeyDiscriminator_ProducesNoGeneratorDiagnostics()
    {
        GeneratorRun run = GeneratorTestHost.Run(PolymorphicSource);

        Assert.Empty(run.GeneratorDiagnostics);
    }

    [Fact]
    public void PolymorphicRowKeyDiscriminator_CompilesWithoutErrors()
    {
        GeneratorRun run = GeneratorTestHost.Run(PolymorphicSource);

        Assert.Empty(run.CompilationErrors);
    }

    [Fact]
    public void PolymorphicPartitionKeyDiscriminator_CompilesWithoutErrors()
    {
        GeneratorRun run = GeneratorTestHost.Run(PartitionKeyModeSource);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Contains(run.GeneratedFiles, file => file.HintName.Contains("PropVehicle", StringComparison.Ordinal));
    }

    [Fact]
    public void PolymorphicDeduplication_CombinesGenericAndNonGenericAttributes()
    {
        GeneratorRun run = GeneratorTestHost.Run(DedupSource);

        Assert.Empty(run.GeneratorDiagnostics);
        Assert.Empty(run.CompilationErrors);
        Assert.Single(run.GeneratedFiles, file => file.HintName.Contains("DedupBase", StringComparison.Ordinal) && file.HintName.Contains("PolymorphicTable", StringComparison.Ordinal));
    }

    [Fact]
    public void NonPartialPolymorphicBase_ReportsTSG002()
    {
        const string source = """
            using TableStorage;

            namespace Sample.Polymorphism;

            public sealed class NonPartialDerived : NonPartialBase
            {
            }

            [TableDerivedType<NonPartialDerived>("derived")]
            public abstract class NonPartialBase
            {
                public string PartitionKey { get; set; } = string.Empty;
                public string RowKey { get; set; } = string.Empty;
            }
            """;

        GeneratorRun run = GeneratorTestHost.Run(source);

        Diagnostic diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "TSG002");
        Assert.Equal(DiagnosticSeverity.Info, diagnostic.Severity);
    }

    [Fact]
    public void DerivedTypeNotInheritingFromBase_ReportsTSG003()
    {
        const string source = """
            using TableStorage;

            namespace Sample.Polymorphism;

            public sealed class Unrelated
            {
            }

            [TableDerivedType<Unrelated>("unrelated")]
            public abstract partial class PartialBase
            {
                public string PartitionKey { get; set; } = string.Empty;
                public string RowKey { get; set; } = string.Empty;
            }
            """;

        GeneratorRun run = GeneratorTestHost.Run(source);

        Diagnostic diagnostic = Assert.Single(run.GeneratorDiagnostics, d => d.Id == "TSG003");
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
    }

    [Fact]
    public void TableSetModelGenerator_IsCachedOnSecondRunWithUnchangedCompilation()
    {
        CSharpCompilation compilation = GeneratorTestHost.CreateCompilation(PartitionKeyModeSource);
        CSharpGeneratorDriver driver = GeneratorTestHost.CreateDriver(
            driverOptions: new GeneratorDriverOptions(default, trackIncrementalGeneratorSteps: true));

        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);
        driver = (CSharpGeneratorDriver)driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        IncrementalGeneratorRunStep[] steps = [.. driver.GetRunResult().Results
            .SelectMany(result => result.TrackedSteps)
            .Where(step => step.Key == "TableSet.CombinedData")
            .SelectMany(step => step.Value)];
        Assert.NotEmpty(steps);
        Assert.All(steps.SelectMany(step => step.Outputs), output => Assert.Equal(IncrementalStepRunReason.Cached, output.Reason));
    }
}
