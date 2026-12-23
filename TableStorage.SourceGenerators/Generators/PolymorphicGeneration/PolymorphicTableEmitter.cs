using System.Text;
using TableStorage.SourceGenerators.Generators.TableSetGeneration.CodeGeneration;
using TableStorage.SourceGenerators.Models;

namespace TableStorage.SourceGenerators.Generators.PolymorphicGeneration;

/// <summary>
/// Emits Table Storage source code for a polymorphic base class:
/// <list type="bullet">
///   <item><description><c>ITableEntity</c> implementation (only emitting missing properties)</description></item>
///   <item><description>Nested AOT-safe, zero-reflection <c>__PolymorphicTableMapper</c> implementing <c>IPolymorphicEntityMapper&lt;TBase&gt;</c></description></item>
///   <item><description><c>CreateTableSet</c> factory method matching <c>TableContextGenerator</c></description></item>
/// </list>
/// </summary>
internal static class PolymorphicTableEmitter
{
    /// <summary>
    /// Generates the Table Storage partial class source for a polymorphic base class,
    /// or returns <c>null</c> if Table Storage generation does not apply.
    /// </summary>
    public static (string FileName, string Source)? Emit(in PolymorphicClassToGenerate model)
    {
        if (!model.IsPartial || !model.HasTableStorage)
        {
            return null;
        }

        List<PolymorphicDerivedType> concreteDerived = [];
        foreach (PolymorphicDerivedType derived in model.DerivedTypes)
        {
            if (!derived.IsAbstract && !derived.DisableTables)
            {
                concreteDerived.Add(derived);
            }
        }

        if (concreteDerived.Count == 0)
        {
            return null;
        }

        // Order most-derived types first so `if (entity is ...)` matches subclasses before base classes
        List<PolymorphicDerivedType> orderedForTypeSwitch = [.. concreteDerived];
        orderedForTypeSwitch.Sort(static (a, b) => b.InheritanceDepth.CompareTo(a.InheritanceDepth));

        StringBuilder sb = new(2048);
        sb.Append(Header.Value);

        CodeGenerationBase.GenerateNamespaceStart(sb, model.Namespace);

        EmitClassHeader(sb, model);
        EmitTableEntityProperties(sb, model);
        EmitFactoryMethod(sb, model);
        EmitMapperClass(sb, model, concreteDerived, orderedForTypeSwitch);

        sb.Append(@"
    }
");

        CodeGenerationBase.GenerateNamespaceEnd(sb, model.Namespace);

        string fileName = string.IsNullOrEmpty(model.Namespace) || model.Namespace == "<global namespace>"
            ? $"{model.Name}.PolymorphicTable"
            : $"{model.Namespace}.{model.Name}.PolymorphicTable";

        return (fileName, sb.ToString());
    }

    private static void EmitClassHeader(StringBuilder sb, in PolymorphicClassToGenerate model)
    {
        sb.Append(@"
    partial class ").Append(model.Name).Append(@" : global::Azure.Data.Tables.ITableEntity
    {");
    }

    private static void EmitTableEntityProperties(StringBuilder sb, in PolymorphicClassToGenerate model)
    {
        if (!model.HasPartitionKeyProperty)
        {
            if (!string.IsNullOrEmpty(model.PartitionKeyProxy))
            {
                sb.Append(@"
        string global::Azure.Data.Tables.ITableEntity.PartitionKey { get => ").Append(model.PartitionKeyProxy).Append("; set => ").Append(model.PartitionKeyProxy).Append(" = value; }");
            }
            else
            {
                sb.Append(@"
        [global::System.Runtime.Serialization.IgnoreDataMember]
        public string PartitionKey { get; set; }");
            }
        }

        if (!model.HasRowKeyProperty)
        {
            if (!string.IsNullOrEmpty(model.RowKeyProxy))
            {
                sb.Append(@"

        string global::Azure.Data.Tables.ITableEntity.RowKey { get => ").Append(model.RowKeyProxy).Append("; set => ").Append(model.RowKeyProxy).Append(" = value; }");
            }
            else
            {
                sb.Append(@"

        [global::System.Runtime.Serialization.IgnoreDataMember]
        public string RowKey { get; set; }");
            }
        }

        if (!model.HasTimestampProperty)
        {
            sb.Append(@"

        [global::System.Runtime.Serialization.IgnoreDataMember]
        public global::System.DateTimeOffset? Timestamp { get; set; }");
        }

        if (!model.HasETagProperty)
        {
            sb.Append(@"

        [global::System.Runtime.Serialization.IgnoreDataMember]
        public global::Azure.ETag ETag { get; set; } = global::Azure.ETag.All;");
        }
    }

    private static void EmitFactoryMethod(StringBuilder sb, in PolymorphicClassToGenerate model)
    {
        sb.Append(@"

        private static readonly global::TableStorage.IPolymorphicEntityMapper<").Append(model.FullTypeName).Append(@"> s_tableMapper = new __PolymorphicTableMapper();

        [global::System.ComponentModel.EditorBrowsable(global::System.ComponentModel.EditorBrowsableState.Never)]
        public static global::TableStorage.TableSet<").Append(model.FullTypeName).Append(@"> CreateTableSet(global::TableStorage.ICreator creator, string name, global::System.Func<global::System.Type, global::TableStorage.ModelInfo> infoProvider)
        {
            return creator.CreatePolymorphicSet<").Append(model.FullTypeName).Append(@">(name, infoProvider, s_tableMapper);
        }");
    }

    private static void EmitMapperClass(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived,
        List<PolymorphicDerivedType> orderedForTypeSwitch)
    {
        string escapedColumn = EscapeStringLiteral(model.DiscriminatorColumn);
        string modeExpression = model.DiscriminatorMode switch
        {
            PolymorphicDiscriminatorMode.DollarType => "global::TableStorage.TableDiscriminatorMode.DollarType",
            PolymorphicDiscriminatorMode.PartitionKey => "global::TableStorage.TableDiscriminatorMode.PartitionKey",
            PolymorphicDiscriminatorMode.RowKey => "global::TableStorage.TableDiscriminatorMode.RowKey",
            _ => "null"
        };

        sb.Append(@"

        private sealed class __PolymorphicTableMapper : global::TableStorage.IPolymorphicEntityMapper<").Append(model.FullTypeName).Append(@">
        {
            public string DiscriminatorColumn => """).Append(escapedColumn).Append(@""";

            public global::TableStorage.TableDiscriminatorMode? DiscriminatorMode => ").Append(modeExpression).Append(';');

        EmitTryGetDiscriminatorValue(sb, concreteDerived);
        EmitGetDiscriminatorValuesForType(sb, concreteDerived);
        EmitToTableEntity(sb, model, orderedForTypeSwitch, escapedColumn);
        EmitFromTableEntity(sb, model, concreteDerived, escapedColumn);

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

    private static void EmitToTableEntity(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> orderedForTypeSwitch,
        string escapedColumn)
    {
        sb.Append(@"

            public global::Azure.Data.Tables.ITableEntity ToTableEntity(").Append(model.FullTypeName).Append(@" entity, bool changesOnly)
            {
                if (entity is null)
                {
                    throw new global::System.ArgumentNullException(nameof(entity));
                }");

        bool isPartitionKeyMode = model.DiscriminatorMode == PolymorphicDiscriminatorMode.PartitionKey;
        bool isRowKeyMode = model.DiscriminatorMode == PolymorphicDiscriminatorMode.RowKey;
        bool isColumnMode = !isPartitionKeyMode && !isRowKeyMode;

        for (int i = 0; i < orderedForTypeSwitch.Count; i++)
        {
            PolymorphicDerivedType derived = orderedForTypeSwitch[i];
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);

            sb.Append(@"

                if (entity is ").Append(derived.FullTypeName).Append(" _typed_").Append(i).Append(@")
                {
                    if (changesOnly && _typed_").Append(i).Append(" is global::TableStorage.IChangeTracking _ct_").Append(i).Append(@")
                    {
                        global::Azure.Data.Tables.ITableEntity _partial_").Append(i).Append(" = _ct_").Append(i).Append(".GetEntity();");

            if (isPartitionKeyMode)
            {
                sb.Append(@"
                        _partial_").Append(i).Append(".PartitionKey = \"").Append(escapedDisc).Append("\";");
            }
            else if (isRowKeyMode)
            {
                sb.Append(@"
                        _partial_").Append(i).Append(".RowKey = \"").Append(escapedDisc).Append("\";");
            }
            else
            {
                sb.Append(@"
                        if (_partial_").Append(i).Append(" is global::Azure.Data.Tables.TableEntity _partialTe_").Append(i).Append(@")
                        {
                            _partialTe_").Append(i).Append("[\"").Append(escapedColumn).Append("\"] = \"").Append(escapedDisc).Append(@""";
                        }");
            }

            sb.Append(@"
                        return _partial_").Append(i).Append(@";
                    }

                    global::Azure.Data.Tables.ITableEntity _entityRef_").Append(i).Append(" = _typed_").Append(i).Append(';');

            if (isPartitionKeyMode)
            {
                sb.Append(@"
                    string _pk_").Append(i).Append(" = \"").Append(escapedDisc).Append("\";");
            }
            else
            {
                sb.Append(@"
                    string _pk_").Append(i).Append(" = _entityRef_").Append(i).Append(".PartitionKey;");
            }

            if (isRowKeyMode)
            {
                sb.Append(@"
                    string _rk_").Append(i).Append(" = \"").Append(escapedDisc).Append("\";");
            }
            else
            {
                sb.Append(@"
                    string _rk_").Append(i).Append(" = _entityRef_").Append(i).Append(".RowKey;");
            }

            sb.Append(@"
                    var _te_").Append(i).Append(" = new global::Azure.Data.Tables.TableEntity(_pk_").Append(i).Append(", _rk_").Append(i).Append(@")
                    {
                        ETag = _entityRef_").Append(i).Append(@".ETag
                    };

                    if (_typed_").Append(i).Append(" is global::System.Collections.Generic.IDictionary<string, object> _dict_").Append(i).Append(@")
                    {
                        foreach (var _kvp in _dict_").Append(i).Append(@")
                        {
                            if (_kvp.Key == ""PartitionKey"" || _kvp.Key == ""RowKey"" || _kvp.Key == ""Timestamp"" || _kvp.Key == ""odata.etag"" || _kvp.Key == ""ETag"")
                            {
                                continue;
                            }

                            _te_").Append(i).Append(@"[_kvp.Key] = _kvp.Value;
                        }
                    }");

            if (isColumnMode)
            {
                sb.Append(@"

                    _te_").Append(i).Append("[\"").Append(escapedColumn).Append("\"] = \"").Append(escapedDisc).Append("\";");
            }

            sb.Append(@"

                    return _te_").Append(i).Append(@";
                }");
        }

        sb.Append(@"

                throw new global::System.NotSupportedException(""Type '"" + entity.GetType().FullName + ""' is not a registered derived type of '").Append(EscapeStringLiteral(model.Name)).Append(@"'."");
            }");
    }

    private static void EmitFromTableEntity(
        StringBuilder sb,
        in PolymorphicClassToGenerate model,
        List<PolymorphicDerivedType> concreteDerived,
        string escapedColumn)
    {
        sb.Append(@"

            public ").Append(model.FullTypeName).Append(@" FromTableEntity(global::Azure.Data.Tables.TableEntity tableEntity)
            {
                if (tableEntity is null)
                {
                    return null;
                }
");

        if (model.DiscriminatorMode == PolymorphicDiscriminatorMode.PartitionKey)
        {
            sb.Append(@"
                string discriminator = tableEntity.PartitionKey;");
        }
        else if (model.DiscriminatorMode == PolymorphicDiscriminatorMode.RowKey)
        {
            sb.Append(@"
                string discriminator = tableEntity.RowKey;");
        }
        else
        {
            sb.Append(@"
                string discriminator = tableEntity.TryGetValue(""").Append(escapedColumn).Append(@""", out object rawDiscriminator) ? rawDiscriminator as string : null;");
        }

        sb.Append(@"

                switch (discriminator)
                {");

        foreach (PolymorphicDerivedType derived in concreteDerived)
        {
            string escapedDisc = EscapeStringLiteral(derived.DiscriminatorValue);

            sb.Append(@"
                    case """).Append(escapedDisc).Append(@""":
                    {
                        var instance = new ").Append(derived.FullTypeName).Append(@"();
                        global::Azure.Data.Tables.ITableEntity entityRef = instance;
                        entityRef.PartitionKey = tableEntity.PartitionKey;
                        entityRef.RowKey = tableEntity.RowKey;
                        entityRef.Timestamp = tableEntity.Timestamp;
                        entityRef.ETag = tableEntity.ETag;

                        if (instance is global::System.Collections.Generic.IDictionary<string, object> dict)
                        {
                            foreach (var kvp in tableEntity)
                            {
                                if (kvp.Value is null || kvp.Key == ""PartitionKey"" || kvp.Key == ""RowKey"" || kvp.Key == ""Timestamp"" || kvp.Key == ""odata.etag"" || kvp.Key == ""ETag"")
                                {
                                    continue;
                                }

                                dict[kvp.Key] = kvp.Value;
                            }
                        }");

            if (derived.TrackChanges)
            {
                sb.Append(@"

                        if (instance is global::TableStorage.IChangeTracking changeTracking)
                        {
                            changeTracking.AcceptChanges();
                        }");
            }

            sb.Append(@"

                        return instance;
                    }");
        }

        sb.Append(@"
                    default:
                        return null;
                }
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
