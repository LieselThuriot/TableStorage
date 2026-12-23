using System.Linq.Expressions;

namespace TableStorage.Visitors;

internal readonly struct TagCollectionEntry(string value, string operand)
{
    public string Operand { get; } = operand;
    public string Value { get; } = value;
}

internal readonly struct TagCollection
{
    private readonly Dictionary<string, HashSet<TagCollectionEntry>> _tags;

    public TagCollection()
    {
        _tags = [];
    }

    public void Set(string tag, string value, string operand)
    {
        if (!_tags.TryGetValue(tag, out HashSet<TagCollectionEntry>? count))
        {
            _tags[tag] = count = [];
        }

        count.Add(new(value, operand));
    }

    public bool IsUnique() => _tags.Values.All(x => x.Count is 1);

    public bool HasOthersThanDefaultKeys() => _tags.Keys.Count > 2 || _tags.Keys.Any(x => x is not ("partition" or "row"));

    public ILookup<string, TagCollectionEntry> ToLookup() => _tags.SelectMany(x => x.Value.Select(value => (x.Key, value))).ToLookup(x => x.Key, x => x.value);
}

internal sealed class BlobQueryVisitor(ModelInfo modelInfo, IEnumerable<string> tags) : ExpressionVisitor
{
    private readonly string _partitionKeyName = modelInfo.PartitionKey;
    private readonly string _rowKeyName = modelInfo.RowKey;
    private readonly IEnumerable<string> _tags = tags;

    private bool _simpleFilter = true;
    public bool SimpleFilter => _simpleFilter && Tags.IsUnique();

    private bool _error;
    private bool _operandError;
    public bool Error => _error || _operandError;
    public bool OperandError => !_error && _operandError;
    public string? Filter { get; private set; }

    public bool TagOnlyFilter { get; private set; } = true;

    public TagCollection Tags { get; } = new();
    private readonly Dictionary<Expression, string> _filters = [];

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is ParameterExpression)
        {
            return node;
        }

        Expression? instance = Visit(node.Expression);

        if (ExpressionEvaluator.TryEvaluateMember(node, instance, out ConstantExpression constant))
        {
            return constant;
        }

        return node.Update(instance);
    }

    protected override Expression VisitInvocation(InvocationExpression node)
    {
        if (node.Expression is LambdaExpression lambda)
        {
            return Visit(lambda.Body);
        }

        return base.VisitInvocation(node);
    }

    protected override Expression VisitUnary(UnaryExpression node)
    {
        if (node.NodeType is ExpressionType.Not)
        {
            _error = true;
            _simpleFilter = false;
            TagOnlyFilter = false;
        }

        return base.VisitUnary(node);
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        node = (BinaryExpression)base.VisitBinary(node);

        if (node.Left is not BinaryExpression && node.Right is not BinaryExpression)
        {
            bool success = TryGetFilterFor(node.Left, node.Right, node.NodeType, out string? filter) ||
                            TryGetFilterFor(node.Right, node.Left, FlipOperand(node.NodeType), out filter);

            if (success)
            {
                _filters[node] = Filter = filter!;
            }
            else
            {
                _filters[node] = "";
                _simpleFilter = false;
            }
        }
        else
        {
            if (_filters.TryGetValue(node.Left, out string? left) && _filters.TryGetValue(node.Right, out string? right))
            {
                if (left is "")
                {
                    if (node.NodeType is ExpressionType.Or or ExpressionType.OrElse)
                    {
                        _error = true;
                    }

                    _filters[node] = Filter = right;
                }
                else if (right is "")
                {
                    if (node.NodeType is ExpressionType.Or or ExpressionType.OrElse)
                    {
                        _error = true;
                    }

                    _filters[node] = Filter = left;
                }
                else
                {
                    _filters[node] = Filter = $"{left} {ToSqlOperand(node.NodeType)} {right}";
                }
            }
            else if (_simpleFilter)
            {
                _error = true;
            }
        }

        return node;
    }

    private bool TryGetFilterFor(Expression left, Expression right, ExpressionType type, out string? filter)
    {
        if (TryUnwrapMember(left, out MemberExpression member, out Type? enumType) &&
            member.Expression is ParameterExpression or UnaryExpression { NodeType: ExpressionType.Convert })
        {
            bool isPartition = member.Member.Name == _partitionKeyName || member.Member.Name is nameof(IBlobEntity.PartitionKey);
            bool isRow = !isPartition && (member.Member.Name == _rowKeyName || member.Member.Name is nameof(IBlobEntity.RowKey));
            bool isTag = !isPartition && !isRow && _tags.Contains(member.Member.Name);

            if (isPartition || isRow || isTag)
            {
                if (enumType is not null && type is not (ExpressionType.Equal or ExpressionType.NotEqual))
                {
                    _error = true;
                    _simpleFilter = false;
                    TagOnlyFilter = false;
                    filter = null;
                    return false;
                }

                string? value = GetTagValue(right, enumType);
                if (value is not null)
                {
                    string sqlOperand = ToSqlOperand(type);
                    if (isPartition)
                    {
                        filter = $"partition {sqlOperand} '{EscapeTagLiteral(value)}'";
                        Tags.Set("partition", value, sqlOperand);
                    }
                    else if (isRow)
                    {
                        filter = $"row {sqlOperand} '{EscapeTagLiteral(value)}'";
                        Tags.Set("row", value, sqlOperand);
                    }
                    else
                    {
                        filter = $"""
                        "{member.Member.Name}" {sqlOperand} '{EscapeTagLiteral(value)}'
                        """;
                        Tags.Set(member.Member.Name, value, sqlOperand);
                    }

                    return true;
                }
            }
            else
            {
                _simpleFilter = false;
                TagOnlyFilter = false;
            }
        }

        filter = null;
        return false;
    }

    private static bool TryUnwrapMember(Expression expression, out MemberExpression member, out Type? enumType)
    {
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Operand: MemberExpression convertedMember })
        {
            Type underlying = Nullable.GetUnderlyingType(convertedMember.Type) ?? convertedMember.Type;
            if (underlying.IsEnum)
            {
                member = convertedMember;
                enumType = underlying;
                return true;
            }
        }

        if (expression is MemberExpression directMember)
        {
            Type underlying = Nullable.GetUnderlyingType(directMember.Type) ?? directMember.Type;
            member = directMember;
            enumType = underlying.IsEnum ? underlying : null;
            return true;
        }

        member = null!;
        enumType = null;
        return false;
    }

    private static ExpressionType FlipOperand(ExpressionType type) => type switch
    {
        ExpressionType.LessThan => ExpressionType.GreaterThan,
        ExpressionType.LessThanOrEqual => ExpressionType.GreaterThanOrEqual,
        ExpressionType.GreaterThan => ExpressionType.LessThan,
        ExpressionType.GreaterThanOrEqual => ExpressionType.LessThanOrEqual,
        _ => type,
    };

    private static string EscapeTagLiteral(string value)
#if NET
        => value.Replace("'", "''", StringComparison.Ordinal);
#else
        => value.Replace("'", "''");
#endif

    private string? GetTagValue(Expression node, Type? enumType)
    {
        object? value = GetValue(node, enumType);
        if (value is null)
        {
            return null;
        }

        if (enumType is not null)
        {
            if (value.GetType() == enumType)
            {
                return value.ToString();
            }

            if (value.GetType() == Enum.GetUnderlyingType(enumType))
            {
                return Enum.ToObject(enumType, value).ToString();
            }

            _error = true;
            return null;
        }

        return value.ToString();
    }

    private object? GetValue(Expression node, Type? enumType)
    {
        while (node is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary &&
               IsLosslessConvert(unary, enumType))
        {
            node = unary.Operand;
        }

        if (ExpressionEvaluator.TryGetValue(node, out object? value))
        {
            return value;
        }

        _error = true;
        return null;
    }

    private static bool IsLosslessConvert(UnaryExpression unary, Type? enumType)
    {
        Type from = unary.Operand.Type;
        Type to = unary.Type;

        if (from == to || Nullable.GetUnderlyingType(to) == from)
        {
            return true;
        }

        if (enumType is not null)
        {
            Type underlying = Enum.GetUnderlyingType(enumType);
            Type fromNonNullable = Nullable.GetUnderlyingType(from) ?? from;
            Type toNonNullable = Nullable.GetUnderlyingType(to) ?? to;
            bool fromIsNullable = Nullable.GetUnderlyingType(from) is not null;
            bool toIsNullable = Nullable.GetUnderlyingType(to) is not null;

            if (fromNonNullable == enumType && toNonNullable == underlying && (!fromIsNullable || toIsNullable))
            {
                return true;
            }
        }

        return false;
    }

    private string ToSqlOperand(ExpressionType type)
    {
        // https://learn.microsoft.com/en-us/rest/api/storageservices/find-blobs-by-tags?tabs=microsoft-entra-id#remarks
        switch (type)
        {
            case ExpressionType.And:
            case ExpressionType.AndAlso:
                return "and";

            case ExpressionType.Or:
            case ExpressionType.OrElse:
                _operandError = true;
                return "or";

            case ExpressionType.Equal:
                return "=";

            case ExpressionType.NotEqual:
                _operandError = true;
                return "!=";

            case ExpressionType.GreaterThan:
                return ">";

            case ExpressionType.GreaterThanOrEqual:
                return ">=";

            case ExpressionType.LessThan:
                return "<";

            case ExpressionType.LessThanOrEqual:
                return "<=";

            default:
                _error = true;
                return "";
        }
    }
}