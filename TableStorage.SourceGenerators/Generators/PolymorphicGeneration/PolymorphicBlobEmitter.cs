using System.Text;
using TableStorage.SourceGenerators.Generators.TableSetGeneration.CodeGeneration;
using TableStorage.SourceGenerators.Models;

namespace TableStorage.SourceGenerators.Generators.PolymorphicGeneration;

/// <summary>
/// Emits Blob Storage source code for a polymorphic base class:
/// <list type="bullet">
///   <item><description><c>IBlobEntity</c> implementation (only emitting missing properties and explicit indexer)</description></item>
///   <item><description>Nested AOT-safe, zero-reflection <c>__PolymorphicBlobMapper</c> implementing <c>IPolymorphicBlobMapper&lt;TBase&gt;</c></description></item>
///   <item><description><c>CreateBlobSet</c> and <c>CreateAppendBlobSet</c> factory methods matching <c>TableContextGenerator</c></description></item>
/// </list>
/// </summary>
internal static class PolymorphicBlobEmitter
{
    /// <summary>
    /// Generates the Blob Storage partial class source for a polymorphic base class,
    /// or returns <c>null</c> if Blob Storage generation does not apply.
    /// </summary>
    public static (string FileName, string Source)? Emit(in PolymorphicClassToGenerate model)
    {
        if (!model.IsPartial || !model.HasBlobStorage)
        {
            return null;
        }

        List<PolymorphicDerivedType> concreteDerived = [];
        bool tableEmitterRan = false;

        foreach (PolymorphicDerivedType derived in model.DerivedTypes)
        {
            if (!derived.IsAbstract)
            {
                if (model.HasTableStorage && !derived.DisableTables)
                {
                    tableEmitterRan = true;
                }

                if (derived.SupportBlobs)
                {
                    concreteDerived.Add(derived);
                }
            }
        }

        if (concreteDerived.Count == 0)
        {
            return null;
        }

        // Order most-derived types first so `if (entity is ...)` matches subclasses before base classes
        List<PolymorphicDerivedType> orderedForTypeSwitch = [.. concreteDerived];
        orderedForTypeSwitch.Sort(static (a, b) => b.InheritanceDepth.CompareTo(a.InheritanceDepth));

        string discriminatorTagKey = ResolveDiscriminatorTagKey(model);

        StringBuilder sb = new(2048);
        sb.Append(Header.Value);

        CodeGenerationBase.GenerateNamespaceStart(sb, model.Namespace);

        EmitClassHeader(sb, model);
        EmitBlobEntityMembers(sb, model, orderedForTypeSwitch, tableEmitterRan);
        EmitFactoryMethods(sb, model, concreteDerived, discriminatorTagKey);
        EmitMapperClass(sb, model, concreteDerived, orderedForTypeSwitch, discriminatorTagKey);

        sb.Append(@"
    }
");

        CodeGenerationBase.GenerateNamespaceEnd(sb, model.Namespace);

        string fileName = string.IsNullOrEmpty(model.Namespace) || model.Namespace == "<global namespace>"
            ? $"{model.Name}.PolymorphicBlob"
            : $"{model.Namespace}.{model.Name}.PolymorphicBlob";

        return (fileName, sb.ToString());
    }

    private static string ResolveDiscriminatorTagKey(in PolymorphicClassToGenerate model)
    {
        return model.DiscriminatorMode switch
        {
            PolymorphicDiscriminatorMode.DollarType => "type",
            PolymorphicDiscriminatorMode.PartitionKey => "partition",
            PolymorphicDiscriminatorMode.RowKey => "row",
            _ => model.DiscriminatorColumn
        };
    }

    private static void EmitClassHeader(StringBuilder sb, in PolymorphicClassToGenerate model)
    {
        sb.Append(@"
    partial class ").Append(model.Name).Append(@" : global::TableStorage.IBlobEntity
    {");
    }

    private static void EmitBlobEntityMembers(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> orderedForTypeSwitch,
        bool tableEmitterRan)
    {
        if (!model.HasPartitionKeyProperty)
        {
            if (!string.IsNullOrEmpty(model.PartitionKeyProxy))
            {
                sb.Append(@"
        string global::TableStorage.IBlobEntity.PartitionKey => ").Append(model.PartitionKeyProxy).Append(';');
            }
            else if (!tableEmitterRan)
            {
                sb.Append(@"
        public string PartitionKey { get; set; }");
            }
        }

        if (!model.HasRowKeyProperty)
        {
            if (!string.IsNullOrEmpty(model.RowKeyProxy))
            {
                sb.Append(@"

        string global::TableStorage.IBlobEntity.RowKey => ").Append(model.RowKeyProxy).Append(';');
            }
            else if (!tableEmitterRan)
            {
                sb.Append(@"

        public string RowKey { get; set; }");
            }
        }

        // Explicit interface indexer avoids CS0108 on derived [TableSet] classes that emit `public object this[string key]`
        sb.Append(@"

        object global::TableStorage.IBlobEntity.this[string key]
        {
            get
            {");

        for (int i = 0; i < orderedForTypeSwitch.Count; i++)
        {
            PolymorphicDerivedType derived = orderedForTypeSwitch[i];
            sb.Append(@"
                if (this is ").Append(derived.FullTypeName).Append(" _d_").Append(i).Append(@")
                {
                    return _d_").Append(i).Append(@"[key];
                }");
        }

        sb.Append(@"

                switch (key)
                {
                    case ""PartitionKey"": return ((global::TableStorage.IBlobEntity)this).PartitionKey;
                    case ""RowKey"": return ((global::TableStorage.IBlobEntity)this).RowKey;
                    default: return null;
                }
            }
        }");
    }

    private static void EmitFactoryMethods(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived,
        string discriminatorTagKey)
    {
        List<string> allTags = [];
        HashSet<string> seenTags = [with(StringComparer.Ordinal)];

        if (model.DiscriminatorMode is null && seenTags.Add(discriminatorTagKey))
        {
            allTags.Add(discriminatorTagKey);
        }

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            foreach (string tag in derived.BlobTagProperties)
            {
                if (seenTags.Add(tag))
                {
                    allTags.Add(tag);
                }
            }
        }

        sb.Append(@"

        private static readonly global::TableStorage.IPolymorphicBlobMapper<").Append(model.FullTypeName).Append(@"> s_blobMapper = new __PolymorphicBlobMapper();

        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::TableStorage.BlobSet<").Append(model.FullTypeName).Append(@"> CreateBlobSet(global::TableStorage.IBlobCreator creator, string name, global::System.Func<global::System.Type, global::TableStorage.ModelInfo> infoProvider)
        {
            return creator.CreatePolymorphicBlobSet<").Append(model.FullTypeName).Append(@">(name, infoProvider, s_blobMapper, [");

        AppendTagList(sb, allTags);

        sb.Append(@"]);
        }

        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::TableStorage.AppendBlobSet<").Append(model.FullTypeName).Append(@"> CreateAppendBlobSet(global::TableStorage.IBlobCreator creator, string name, global::System.Func<global::System.Type, global::TableStorage.ModelInfo> infoProvider)
        {
            return creator.CreatePolymorphicAppendBlobSet<").Append(model.FullTypeName).Append(@">(name, infoProvider, s_blobMapper, [");

        AppendTagList(sb, allTags);

        sb.Append(@"]);
        }");
    }

    private static void AppendTagList(StringBuilder sb, List<string> tags)
    {
        for (int i = 0; i < tags.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append('"').Append(EscapeStringLiteral(tags[i])).Append('"');
        }
    }

    private static void EmitMapperClass(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived,
        List<PolymorphicDerivedType> orderedForTypeSwitch,
        string discriminatorTagKey)
    {
        string escapedTagKey = EscapeStringLiteral(discriminatorTagKey);
        string modeExpression = model.DiscriminatorMode switch
        {
            PolymorphicDiscriminatorMode.DollarType => "global::TableStorage.TableDiscriminatorMode.DollarType",
            PolymorphicDiscriminatorMode.PartitionKey => "global::TableStorage.TableDiscriminatorMode.PartitionKey",
            PolymorphicDiscriminatorMode.RowKey => "global::TableStorage.TableDiscriminatorMode.RowKey",
            _ => "null"
        };

        sb.Append(@"

        private sealed class __PolymorphicBlobMapper : global::TableStorage.IPolymorphicBlobMapper<").Append(model.FullTypeName).Append(@">
        {
            public string DiscriminatorTagKey => """).Append(escapedTagKey).Append(@""";

            public global::TableStorage.TableDiscriminatorMode? DiscriminatorMode => ").Append(modeExpression).Append(';');

        EmitTryGetDiscriminatorValue(sb, concreteDerived);
        EmitGetDiscriminatorValuesForType(sb, concreteDerived);
        EmitSerialize(sb, model, orderedForTypeSwitch);
        EmitDeserializeAsync(sb, model, concreteDerived);
        EmitDeserializeSync(sb, model, concreteDerived);
        EmitGetTags(sb, model, orderedForTypeSwitch, escapedTagKey);

        sb.Append(@"
        }");
    }

    private static void EmitTryGetDiscriminatorValue(StringBuilder sb, List<PolymorphicDerivedType> concreteDerived)
    {
        sb.Append(@"

            public bool TryGetDiscriminatorValue(global::System.Type derivedType, out string value)
            {");

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            sb.Append(@"
                if (derivedType == typeof(").Append(derived.FullTypeName).Append(@"))
                {
                    value = """).Append(EscapeStringLiteral(derived.DiscriminatorValue)).Append(@""";
                    return true;
                }");
        }

        sb.Append(@"

                value = null;
                return false;
            }");
    }

    private static void EmitGetDiscriminatorValuesForType(StringBuilder sb, List<PolymorphicDerivedType> concreteDerived)
    {
        sb.Append(@"

            public global::System.Collections.Generic.IReadOnlyCollection<string> GetDiscriminatorValuesForType(global::System.Type targetType)
            {
                var values = new global::System.Collections.Generic.List<string>(").Append(concreteDerived.Count).Append(@");
                if (targetType is null)
                {
                    return values;
                }");

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            sb.Append(@"
                if (targetType.IsAssignableFrom(typeof(").Append(derived.FullTypeName).Append(@")))
                {
                    values.Add(""").Append(EscapeStringLiteral(derived.DiscriminatorValue)).Append(@""");
                }");
        }

        sb.Append(@"
                return values;
            }");
    }

    private static void EmitSerialize(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> orderedForTypeSwitch)
    {
        sb.Append(@"

            public global::System.BinaryData Serialize(global::TableStorage.IBlobSerializer serializer, string containerName, ").Append(model.FullTypeName).Append(@" entity, out string discriminatorValue)
            {
                if (entity is null)
                {
                    throw new global::System.ArgumentNullException(nameof(entity));
                }");

        for (int i = 0; i < orderedForTypeSwitch.Count; i++)
        {
            PolymorphicDerivedType derived = orderedForTypeSwitch[i];
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);

            sb.Append(@"

                if (entity is ").Append(derived.FullTypeName).Append(" _typed_").Append(i).Append(@")
                {
                    discriminatorValue = """).Append(escapedDisc).Append(@""";
                    return serializer.Serialize<").Append(derived.FullTypeName).Append(@">(containerName, _typed_").Append(i).Append(@");
                }");
        }

        sb.Append(@"

                throw new global::System.NotSupportedException(""Type '"" + entity.GetType().FullName + ""' is not a registered blob derived type of '").Append(EscapeStringLiteral(model.Name)).Append(@"'."");
            }");
    }

    private static string? ResolveHydrateKeyProperty(in PolymorphicClassToGenerate model)
    {
        return model.DiscriminatorMode switch
        {
            PolymorphicDiscriminatorMode.PartitionKey => !string.IsNullOrEmpty(model.PartitionKeyProxy) ? model.PartitionKeyProxy : "PartitionKey",
            PolymorphicDiscriminatorMode.RowKey => !string.IsNullOrEmpty(model.RowKeyProxy) ? model.RowKeyProxy : "RowKey",
            _ => null
        };
    }

    private static void EmitDeserializeAsync(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived)
    {
        string? hydrateKeyProperty = ResolveHydrateKeyProperty(model);

        sb.Append(@"

            public async global::System.Threading.Tasks.ValueTask<").Append(model.FullTypeName).Append(@"> DeserializeAsync(global::TableStorage.IBlobSerializer serializer, string containerName, string discriminatorValue, global::System.IO.Stream content, global::System.Threading.CancellationToken cancellationToken)
            {");

        if (hydrateKeyProperty is not null)
        {
            sb.Append(@"
                ").Append(model.FullTypeName).Append(@" instance;");
        }

        sb.Append(@"
                switch (discriminatorValue)
                {");

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);

            if (hydrateKeyProperty is not null)
            {
                sb.Append(@"
                    case """).Append(escapedDisc).Append(@""":
                        instance = await serializer.DeserializeAsync<").Append(derived.FullTypeName).Append(@">(containerName, content, cancellationToken).ConfigureAwait(false);
                        break;");
            }
            else
            {
                sb.Append(@"
                    case """).Append(escapedDisc).Append(@""":
                        return await serializer.DeserializeAsync<").Append(derived.FullTypeName).Append(@">(containerName, content, cancellationToken).ConfigureAwait(false);");
            }
        }

        sb.Append(@"
                    default:
                        return null;
                }");

        if (hydrateKeyProperty is not null)
        {
            sb.Append(@"

                if (instance is not null)
                {
                    instance.").Append(hydrateKeyProperty).Append(@" = discriminatorValue;
                }

                return instance;");
        }

        sb.Append(@"
            }");
    }

    private static void EmitDeserializeSync(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived)
    {
        string? hydrateKeyProperty = ResolveHydrateKeyProperty(model);

        sb.Append(@"

            public ").Append(model.FullTypeName).Append(@" DeserializeSync(global::TableStorage.IBlobSerializer serializer, string containerName, string discriminatorValue, global::System.BinaryData content)
            {");

        if (hydrateKeyProperty is not null)
        {
            sb.Append(@"
                ").Append(model.FullTypeName).Append(@" instance;");
        }

        sb.Append(@"
                switch (discriminatorValue)
                {");

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);

            if (hydrateKeyProperty is not null)
            {
                sb.Append(@"
                    case """).Append(escapedDisc).Append(@""":
                        instance = global::TableStorage.PolymorphicBlobHelpers.DeserializeSync<").Append(derived.FullTypeName).Append(@">(serializer, containerName, content);
                        break;");
            }
            else
            {
                sb.Append(@"
                    case """).Append(escapedDisc).Append(@""":
                        return global::TableStorage.PolymorphicBlobHelpers.DeserializeSync<").Append(derived.FullTypeName).Append(@">(serializer, containerName, content);");
            }
        }

        sb.Append(@"
                    default:
                        return null;
                }");

        if (hydrateKeyProperty is not null)
        {
            sb.Append(@"

                if (instance is not null)
                {
                    instance.").Append(hydrateKeyProperty).Append(@" = discriminatorValue;
                }

                return instance;");
        }

        sb.Append(@"
            }");
    }

    private static void EmitGetTags(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> orderedForTypeSwitch,
        string escapedTagKey)
    {
        sb.Append(@"

            public global::System.Collections.Generic.Dictionary<string, string> GetTags(").Append(model.FullTypeName).Append(@" entity)
            {
                if (entity is null)
                {
                    throw new global::System.ArgumentNullException(nameof(entity));
                }");

        bool isPartitionKeyMode = model.DiscriminatorMode == PolymorphicDiscriminatorMode.PartitionKey;
        bool isRowKeyMode = model.DiscriminatorMode == PolymorphicDiscriminatorMode.RowKey;
        bool stampSeparateDiscriminatorTag = !isPartitionKeyMode && !isRowKeyMode;

        for (int i = 0; i < orderedForTypeSwitch.Count; i++)
        {
            PolymorphicDerivedType derived = orderedForTypeSwitch[i];
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);
            int capacity = 2 + (stampSeparateDiscriminatorTag ? 1 : 0) + derived.BlobTagProperties.Length;

            sb.Append(@"

                if (entity is ").Append(derived.FullTypeName).Append(" _typed_").Append(i).Append(@")
                {
                    global::TableStorage.IBlobEntity _blobRef_").Append(i).Append(" = _typed_").Append(i).Append(';');

            if (isPartitionKeyMode)
            {
                sb.Append(@"
                    string _pk_").Append(i).Append(" = \"").Append(escapedDisc).Append("\";");
            }
            else
            {
                sb.Append(@"
                    string _pk_").Append(i).Append(" = _blobRef_").Append(i).Append(".PartitionKey;");
            }

            if (isRowKeyMode)
            {
                sb.Append(@"
                    string _rk_").Append(i).Append(" = \"").Append(escapedDisc).Append("\";");
            }
            else
            {
                sb.Append(@"
                    string _rk_").Append(i).Append(" = _blobRef_").Append(i).Append(".RowKey;");
            }

            sb.Append(@"
                    var _tags_").Append(i).Append(" = new global::System.Collections.Generic.Dictionary<string, string>(").Append(capacity).Append(@")
                    {
                        [""partition""] = _pk_").Append(i).Append(@",
                        [""row""] = _rk_").Append(i).Append(@"
                    };");

            if (stampSeparateDiscriminatorTag)
            {
                sb.Append(@"
                    _tags_").Append(i).Append("[\"").Append(escapedTagKey).Append("\"] = \"").Append(escapedDisc).Append("\";");
            }

            for (int j = 0; j < derived.BlobTagProperties.Length; j++)
            {
                string escapedTagProp = EscapeStringLiteral(derived.BlobTagProperties[j]);
                sb.Append(@"
                    object _tagVal_").Append(i).Append('_').Append(j).Append(" = _blobRef_").Append(i).Append("[\"").Append(escapedTagProp).Append(@"""];
                    if (_tagVal_").Append(i).Append('_').Append(j).Append(@" is not null)
                    {
                        _tags_").Append(i).Append("[\"").Append(escapedTagProp).Append("\"] = _tagVal_").Append(i).Append('_').Append(j).Append(@".ToString();
                    }");
            }

            sb.Append(@"
                    return _tags_").Append(i).Append(@";
                }");
        }

        sb.Append(@"

                throw new global::System.NotSupportedException(""Type '"" + entity.GetType().FullName + ""' is not a registered blob derived type of '").Append(EscapeStringLiteral(model.Name)).Append(@"'."");
            }");
    }

    private static string EscapeStringLiteral(string value)
    {
        return value
            .Replace("\\", "\\\\")
            .Replace("\"", "\\\"")
            .Replace("\r", "\\r")
            .Replace("\n", "\\n")
            .Replace("\t", "\\t");
    }
}
