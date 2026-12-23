using System.Linq.Expressions;
using System.Reflection;

namespace TableStorage.Visitors;

internal sealed class BlobTagAccessor(IDictionary<string, string>? dictionary)
{
    private readonly IDictionary<string, string>? _dictionary = dictionary;

    public string? Get(string key) => _dictionary is not null && _dictionary.TryGetValue(key, out string? value) ? value : null;

    public static readonly MethodInfo MethodInfo = typeof(BlobTagAccessor).GetMethod(nameof(Get))!;
}

#if NET
[System.Diagnostics.CodeAnalysis.RequiresDynamicCode("Rewrites lambdas to a different delegate type, which requires dynamic code.")]
#endif
internal sealed class BlobTagQueryVisitor<T>(ModelInfo modelInfo, IReadOnlyCollection<string> tags) : ExpressionVisitor
    where T : IBlobEntity
{
    private readonly string _partitionKeyProxy = modelInfo.PartitionKey;
    private readonly string _rowKeyProxy = modelInfo.RowKey;
    private readonly IReadOnlyCollection<string> _tags = ["partition", "row", .. tags];
    private readonly Dictionary<ParameterExpression, ParameterExpression> _parameterMap = [];

    protected override Expression VisitParameter(ParameterExpression node)
    {
        if (node.Type != typeof(T))
        {
            return node;
        }

        if (!_parameterMap.TryGetValue(node, out ParameterExpression? parameter))
        {
            _parameterMap[node] = parameter = Expression.Parameter(typeof(BlobTagAccessor), node.Name);
        }

        return parameter;
    }

    protected override Expression VisitMember(MemberExpression node)
    {
        if (node.Expression is ParameterExpression or UnaryExpression { NodeType: ExpressionType.Convert })
        {
            string name = node.Member.Name;
            if (name == _partitionKeyProxy || name is nameof(IBlobEntity.PartitionKey))
            {
                name = "partition";
            }
            else if (name == _rowKeyProxy || name is nameof(IBlobEntity.RowKey))
            {
                name = "row";
            }

            if (_tags.Contains(name))
            {
                var expression = Visit(node.Expression);

                if (expression.NodeType is ExpressionType.Convert && expression is UnaryExpression unaryExpression)
                {
                    expression = unaryExpression.Operand;
                }

                return Expression.Call(expression, BlobTagAccessor.MethodInfo, Expression.Constant(name));
            }

            return node;
        }

        if (node.Expression is null or ConstantExpression or MemberExpression &&
            ExpressionEvaluator.TryEvaluateMember(node, out ConstantExpression constant))
        {
            return constant;
        }

        return node;
    }

    protected override Expression VisitInvocation(InvocationExpression node)
    {
        if (node.Expression is LambdaExpression lambdaExpression)
        {
            List<ParameterExpression> parameters = [];
            List<Expression> arguments = [];

            var body = Visit(lambdaExpression.Body);

            if (body is not ConstantExpression)
            {
                parameters = [.. lambdaExpression.Parameters.Select(Visit).Cast<ParameterExpression>()];
                arguments = [.. node.Arguments.Select(x => Visit(x)!)];
                var lambda = Expression.Lambda(body, parameters);
                node = Expression.Invoke(lambda, arguments);
            }
            else
            {
                return body;
            }
        }

        return base.VisitInvocation(node);
    }

    protected override Expression VisitLambda<Tl>(Expression<Tl> node)
    {
        var parameters = node.Parameters.Select(Visit).Cast<ParameterExpression>().ToList();
        var body = Visit(node.Body);
        return Expression.Lambda(body, parameters);
    }

    protected override Expression VisitBinary(BinaryExpression node)
    {
        Expression leftSource = UnwrapEnumConvert(node.Left, out Type? leftEnumType);
        Expression rightSource = UnwrapEnumConvert(node.Right, out Type? rightEnumType);

        var left = Visit(leftSource);
        if (!IsTag(left))
        {
            return Expression.Constant(true);
        }

        var right = Visit(rightSource);
        if (!IsTag(right))
        {
            return Expression.Constant(true);
        }

        if (node.NodeType is not (ExpressionType.And
                                  or ExpressionType.AndAlso
                                  or ExpressionType.Or
                                  or ExpressionType.OrElse
                                  or ExpressionType.ExclusiveOr))
        {
            Type? enumType = leftEnumType ?? rightEnumType;
            if (enumType is not null && node.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
            {
                return Expression.Constant(true);
            }

            left = ConvertConstantToString(left, enumType);
            right = ConvertConstantToString(right, enumType);
        }

        if (left.Type != right.Type)
        {
            return Expression.Constant(true);
        }

        return Expression.MakeBinary(node.NodeType, left, right);

        bool IsTag(Expression expression)
        {
            while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
            {
                expression = unary.Operand;
            }

            if (expression is MemberExpression member)
            {
                string name = member.Member.Name;
                if (name == _partitionKeyProxy || name is nameof(IBlobEntity.PartitionKey))
                {
                    name = "partition";
                }
                else if (name == _rowKeyProxy || name is nameof(IBlobEntity.RowKey))
                {
                    name = "row";
                }

                if (!_tags.Contains(name))
                {
                    return false;
                }
            }

            return true;
        }
    }

    private static Expression UnwrapEnumConvert(Expression expression, out Type? enumType)
    {
        if (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked, Operand: MemberExpression member })
        {
            Type underlying = Nullable.GetUnderlyingType(member.Type) ?? member.Type;
            if (underlying.IsEnum)
            {
                enumType = underlying;
                return member;
            }
        }

        if (expression is MemberExpression directMember)
        {
            Type underlying = Nullable.GetUnderlyingType(directMember.Type) ?? directMember.Type;
            enumType = underlying.IsEnum ? underlying : null;
            return directMember;
        }

        enumType = null;
        return expression;
    }

    private static Expression ConvertConstantToString(Expression expression, Type? enumType)
    {
        Expression unwrapped = expression;
        while (unwrapped is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary &&
               IsLosslessConvert(unary, enumType))
        {
            unwrapped = unary.Operand;
        }

        if (unwrapped is ConstantExpression constant)
        {
            if (constant.Type == typeof(string))
            {
                return constant;
            }

            object? value = constant.Value;
            string? stringValue;
            if (value is null)
            {
                stringValue = null;
            }
            else if (enumType is not null)
            {
                if (value.GetType() == enumType)
                {
                    stringValue = value.ToString();
                }
                else if (value.GetType() == Enum.GetUnderlyingType(enumType))
                {
                    stringValue = Enum.ToObject(enumType, value).ToString();
                }
                else
                {
                    return expression;
                }
            }
            else
            {
                stringValue = value.ToString();
            }

            return Expression.Constant(stringValue, typeof(string));
        }

        return expression;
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
}