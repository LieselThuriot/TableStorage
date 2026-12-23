using System.Text;
using TableStorage.SourceGenerators.Models;

namespace TableStorage.SourceGenerators.Generators.TableSetGeneration.CodeGeneration;

/// <summary>
/// Generates factory methods and blob support functionality.
/// </summary>
internal static class FactoryGenerator
{
    /// <summary>
    /// Generates the CreateTableSet factory method.
    /// </summary>
    /// <param name="sb">The StringBuilder to append to.</param>
    /// <param name="classToGenerate">The class configuration.</param>
    /// <param name="context">The model context.</param>
    public static void GenerateTableSetFactoryMethod(StringBuilder sb, ClassToGenerate classToGenerate, in ModelContext context)
    {
        sb.Append(@"
        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static ").Append(classToGenerate.InheritsTableEntityMembers ? "new " : string.Empty).Append(@"global::TableStorage.TableSet<").Append(classToGenerate.Name).Append(@"> CreateTableSet(global::TableStorage.ICreator creator, string name, global::System.Func<global::System.Type, global::TableStorage.ModelInfo> infoProvider)
        {
            return creator.CreateSet");

        if (context.HasChangeTracking)
        {
            sb.Append("WithChangeTracking");
        }

        sb.Append('<').Append(classToGenerate.Name).Append(@">(name, infoProvider);
        }
");
    }

    /// <summary>
    /// Generates blob support members including CreateBlobSet and CreateAppendBlobSet methods.
    /// </summary>
    /// <param name="sb">The StringBuilder to append to.</param>
    /// <param name="classToGenerate">The class configuration.</param>
    /// <param name="context">The model context.</param>
    public static void GenerateBlobSupportMembers(StringBuilder sb, ClassToGenerate classToGenerate, in ModelContext context)
    {
        // Generate PartitionKey and RowKey implementation for IBlobEntity
        if (context.HasPartitionKeyProxy)
        {
            sb.Append(@"
        string global::TableStorage.IBlobEntity.PartitionKey => ").Append(context.RealPartitionKey).Append(';');
        }
        else if (!classToGenerate.WithTablesSupport && !context.InheritsTableEntityMembers)
        {
            sb.Append(@"
        public string PartitionKey { get; set; }");
        }

        sb.AppendLine();

        if (context.HasRowKeyProxy)
        {
            sb.Append(@"
        string global::TableStorage.IBlobEntity.RowKey => ").Append(context.RealRowKey).Append(';');
        }
        else if (!classToGenerate.WithTablesSupport && !context.InheritsTableEntityMembers)
        {
            sb.Append(@"
        public string RowKey { get; set; }");
        }

        // Generate CreateBlobSet method
        GenerateBlobSetFactory(sb, classToGenerate, "BlobSet", "CreateSet");

        // Generate CreateAppendBlobSet method
        GenerateBlobSetFactory(sb, classToGenerate, "AppendBlobSet", "CreateAppendSet");
    }

    private static void GenerateBlobSetFactory(StringBuilder sb, ClassToGenerate classToGenerate, string setType, string methodName)
    {
        sb.Append(@"

        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static ").Append(classToGenerate.InheritsBlobEntityMembers ? "new " : string.Empty).Append(@"global::TableStorage.").Append(setType).Append('<').Append(classToGenerate.Name).Append(@"> Create").Append(setType).Append(@"(global::TableStorage.IBlobCreator creator, string name, global::System.Func<global::System.Type, global::TableStorage.ModelInfo> infoProvider)
        {
            return creator.").Append(methodName).Append('<').Append(classToGenerate.Name).Append(">(name, infoProvider");

        sb.Append(", [");

        foreach (string? tag in classToGenerate.Members.Where(x => x.TagBlob).Select(x => x.Name))
        {
            sb.Append('"').Append(tag).Append("\", ");
        }

        sb.Append(@"]);
        }");
    }
}