using System.Globalization;
using System.Linq.Expressions;
using System.Text;
using Azure;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TableStorage.Visitors;

namespace TableStorage.EntityFrameworkCore.Storage;

internal static class TableEntityODataFilterTranslator
{
    public static string Translate<TEntity>(IReadOnlyEntityType entityType, Expression<Func<TEntity, bool>> filter)
        where TEntity : class
    {
        ArgumentNullException.ThrowIfNull(entityType);
        ArgumentNullException.ThrowIfNull(filter);

        StringBuilder builder = new();
        ParameterExpression parameter = filter.Parameters[0];
        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();

        TranslateExpression(filter.Body, parameter, entityType, pkPropName, rkPropName, builder);
        return builder.ToString();
    }

    public static string? BuildDiscriminatorFilter(IReadOnlyEntityType entityType, out bool hasConcreteTypes)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        if (entityType.BaseType is null)
        {
            hasConcreteTypes = true;
            return null;
        }

        List<IReadOnlyEntityType> concreteTypes = [];
        foreach (IReadOnlyEntityType candidate in entityType.GetDerivedTypesInclusive())
        {
            if (!candidate.IsAbstract())
            {
                concreteTypes.Add(candidate);
            }
        }

        hasConcreteTypes = concreteTypes.Count > 0;
        if (!hasConcreteTypes)
        {
            return null;
        }

        StringBuilder builder = new();
        return TryAppendDiscriminatorFilter(entityType, concreteTypes, builder)
            ? builder.ToString()
            : null;
    }

    public static string? CombineFilters(string? first, string? second)
    {
        if (string.IsNullOrEmpty(first))
        {
            return string.IsNullOrEmpty(second) ? null : second;
        }

        if (string.IsNullOrEmpty(second))
        {
            return first;
        }

        return $"({first}) and ({second})";
    }

    private static void TranslateExpression(
        Expression expression,
        ParameterExpression parameter,
        IReadOnlyEntityType entityType,
        string pkPropName,
        string rkPropName,
        StringBuilder builder)
    {
        expression = UnwrapConvert(expression);

        switch (expression)
        {
            case BinaryExpression { NodeType: ExpressionType.AndAlso } andExpr:
                builder.Append('(');
                TranslateExpression(andExpr.Left, parameter, entityType, pkPropName, rkPropName, builder);
                builder.Append(" and ");
                TranslateExpression(andExpr.Right, parameter, entityType, pkPropName, rkPropName, builder);
                builder.Append(')');
                return;

            case BinaryExpression { NodeType: ExpressionType.OrElse } orExpr:
                builder.Append('(');
                TranslateExpression(orExpr.Left, parameter, entityType, pkPropName, rkPropName, builder);
                builder.Append(" or ");
                TranslateExpression(orExpr.Right, parameter, entityType, pkPropName, rkPropName, builder);
                builder.Append(')');
                return;

            case UnaryExpression { NodeType: ExpressionType.Not } notExpr:
                if (TryGetEntityProperty(notExpr.Operand, parameter, entityType, pkPropName, rkPropName, out string? notColumn, out IReadOnlyProperty? notProp))
                {
                    builder.Append(notColumn);
                    builder.Append(" eq ");
                    AppendODataLiteral(ConvertForProvider(false, notProp), builder);
                    return;
                }

                builder.Append("not (");
                TranslateExpression(notExpr.Operand, parameter, entityType, pkPropName, rkPropName, builder);
                builder.Append(')');
                return;

            case BinaryExpression binary when TryGetComparisonOperator(binary.NodeType, out string? op):
                if (TryTranslateTypeAsNullCheck(binary, parameter, entityType, builder))
                {
                    return;
                }

                if (TryTranslateStringCompare(binary, op, parameter, entityType, pkPropName, rkPropName, builder))
                {
                    return;
                }

                if (TryGetEntityProperty(binary.Left, parameter, entityType, pkPropName, rkPropName, out string? leftCol, out IReadOnlyProperty? leftProp)
                    && TryEvaluateValue(binary.Right, out object? rightVal))
                {
                    builder.Append(leftCol);
                    builder.Append(' ');
                    builder.Append(op);
                    builder.Append(' ');
                    AppendODataLiteral(ConvertForProvider(rightVal, leftProp), builder);
                    return;
                }

                if (TryGetEntityProperty(binary.Right, parameter, entityType, pkPropName, rkPropName, out string? rightCol, out IReadOnlyProperty? rightProp)
                    && TryEvaluateValue(binary.Left, out object? leftVal))
                {
                    builder.Append(rightCol);
                    builder.Append(' ');
                    builder.Append(FlipComparisonOperator(op));
                    builder.Append(' ');
                    AppendODataLiteral(ConvertForProvider(leftVal, rightProp), builder);
                    return;
                }

                throw new NotSupportedException($"The binary expression '{binary}' cannot be translated to an Azure Table Storage OData filter.");

            case MemberExpression when TryGetEntityProperty(expression, parameter, entityType, pkPropName, rkPropName, out string? boolCol, out IReadOnlyProperty? boolProp):
                builder.Append(boolCol);
                builder.Append(" eq ");
                AppendODataLiteral(ConvertForProvider(true, boolProp), builder);
                return;

            case TypeBinaryExpression { NodeType: ExpressionType.TypeIs } typeIs
                when UnwrapConvert(typeIs.Expression) == parameter:
                TranslateTypeIs(typeIs.TypeOperand, entityType, builder);
                return;

            case ConstantExpression { Value: bool boolConst }:
                builder.Append(boolConst ? "true" : "false");
                return;

            default:
                throw new NotSupportedException($"The expression '{expression}' cannot be translated to an Azure Table Storage OData filter.");
        }
    }

    private static bool TryTranslateTypeAsNullCheck(
        BinaryExpression binary,
        ParameterExpression parameter,
        IReadOnlyEntityType entityType,
        StringBuilder builder)
    {
        if (binary.NodeType is not (ExpressionType.Equal or ExpressionType.NotEqual))
        {
            return false;
        }

        Type? targetType = null;
        if (binary.Left is UnaryExpression { NodeType: ExpressionType.TypeAs } leftTypeAs
            && UnwrapConvert(leftTypeAs.Operand) == parameter
            && TryEvaluateValue(binary.Right, out object? rightVal)
            && rightVal is null)
        {
            targetType = leftTypeAs.Type;
        }
        else if (binary.Right is UnaryExpression { NodeType: ExpressionType.TypeAs } rightTypeAs
            && UnwrapConvert(rightTypeAs.Operand) == parameter
            && TryEvaluateValue(binary.Left, out object? leftVal)
            && leftVal is null)
        {
            targetType = rightTypeAs.Type;
        }

        if (targetType is null)
        {
            return false;
        }

        if (binary.NodeType == ExpressionType.Equal)
        {
            builder.Append("not (");
            TranslateTypeIs(targetType, entityType, builder);
            builder.Append(')');
        }
        else
        {
            TranslateTypeIs(targetType, entityType, builder);
        }

        return true;
    }

    private static void TranslateTypeIs(
        Type targetType,
        IReadOnlyEntityType entityType,
        StringBuilder builder)
    {
        if (!entityType.IsTphHierarchy())
        {
            if (targetType.IsAssignableFrom(entityType.ClrType))
            {
                builder.Append("true");
            }
            else
            {
                builder.Append("(PartitionKey eq '' and PartitionKey ne '')");
            }

            return;
        }

        List<IReadOnlyEntityType> matchingTypes = [];
        foreach (IReadOnlyEntityType candidate in entityType.GetDerivedTypesInclusive())
        {
            if (!candidate.IsAbstract() && targetType.IsAssignableFrom(candidate.ClrType))
            {
                matchingTypes.Add(candidate);
            }
        }

        if (matchingTypes.Count == 0 || !TryAppendDiscriminatorFilter(entityType, matchingTypes, builder))
        {
            builder.Append("(PartitionKey eq '' and PartitionKey ne '')");
        }
    }

    private static bool TryAppendDiscriminatorFilter(
        IReadOnlyEntityType entityType,
        IReadOnlyList<IReadOnlyEntityType> concreteTypes,
        StringBuilder builder)
    {
        IReadOnlyProperty? discriminatorProperty = entityType.FindDiscriminatorProperty();
        if (discriminatorProperty is null)
        {
            return false;
        }

        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();
        string discriminatorColumn = GetDiscriminatorColumnName(discriminatorProperty.Name, pkPropName, rkPropName);

        if (concreteTypes.Count == 1)
        {
            builder.Append(discriminatorColumn);
            builder.Append(" eq ");
            AppendODataLiteral(ConvertForProvider(concreteTypes[0].GetDiscriminatorValue(), discriminatorProperty), builder);
            return true;
        }

        builder.Append('(');
        for (int i = 0; i < concreteTypes.Count; i++)
        {
            if (i > 0)
            {
                builder.Append(" or ");
            }

            builder.Append(discriminatorColumn);
            builder.Append(" eq ");
            AppendODataLiteral(ConvertForProvider(concreteTypes[i].GetDiscriminatorValue(), discriminatorProperty), builder);
        }

        builder.Append(')');
        return true;
    }

    private static string GetDiscriminatorColumnName(string propertyName, string pkPropName, string rkPropName)
    {
        if (string.Equals(propertyName, pkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
        {
            return nameof(ITableEntity.PartitionKey);
        }

        if (string.Equals(propertyName, rkPropName, StringComparison.Ordinal)
            || string.Equals(propertyName, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
        {
            return nameof(ITableEntity.RowKey);
        }

        return propertyName;
    }

    private static bool TryTranslateStringCompare(
        BinaryExpression binary,
        string op,
        ParameterExpression parameter,
        IReadOnlyEntityType entityType,
        string pkPropName,
        string rkPropName,
        StringBuilder builder)
    {
        if (binary.Left is MethodCallExpression call
            && TryEvaluateValue(binary.Right, out object? zeroObj)
            && zeroObj is 0)
        {
            Expression? arg1 = null;
            Expression? arg2 = null;

            if (call.Method.DeclaringType == typeof(string)
                && call.Method.Name == nameof(string.Compare)
                && call.Arguments.Count >= 2)
            {
                if (call.Arguments.Count == 2)
                {
                    arg1 = call.Arguments[0];
                    arg2 = call.Arguments[1];
                }
                else if (call.Arguments.Count == 3
                    && TryEvaluateValue(call.Arguments[2], out object? comparisonObj)
                    && comparisonObj is StringComparison.Ordinal)
                {
                    arg1 = call.Arguments[0];
                    arg2 = call.Arguments[1];
                }
                else
                {
                    throw new NotSupportedException(
                        $"The string.Compare call '{call}' cannot be translated to an Azure Table Storage OData filter. Only 2-argument string.Compare or 3-argument string.Compare with StringComparison.Ordinal is supported.");
                }
            }
            else if (call.Method.Name == nameof(string.CompareTo)
                && call.Object is not null
                && call.Arguments.Count == 1)
            {
                arg1 = call.Object;
                arg2 = call.Arguments[0];
            }

            if (arg1 is not null && arg2 is not null)
            {
                if (TryGetEntityProperty(arg1, parameter, entityType, pkPropName, rkPropName, out string? col, out IReadOnlyProperty? prop)
                    && TryEvaluateValue(arg2, out object? val))
                {
                    builder.Append(col);
                    builder.Append(' ');
                    builder.Append(op);
                    builder.Append(' ');
                    AppendODataLiteral(ConvertForProvider(val, prop), builder);
                    return true;
                }

                if (TryGetEntityProperty(arg2, parameter, entityType, pkPropName, rkPropName, out string? col2, out IReadOnlyProperty? prop2)
                    && TryEvaluateValue(arg1, out object? val2))
                {
                    builder.Append(col2);
                    builder.Append(' ');
                    builder.Append(FlipComparisonOperator(op));
                    builder.Append(' ');
                    AppendODataLiteral(ConvertForProvider(val2, prop2), builder);
                    return true;
                }
            }
        }

        return false;
    }

    private static bool TryGetEntityProperty(
        Expression expression,
        ParameterExpression parameter,
        IReadOnlyEntityType entityType,
        string pkPropName,
        string rkPropName,
        out string? columnName,
        out IReadOnlyProperty? property)
    {
        Expression unwrapped = UnwrapConvert(expression);
        if (unwrapped is MemberExpression { Expression: not null } member && UnwrapConvert(member.Expression) == parameter)
        {
            string name = member.Member.Name;
            property = entityType.FindProperty(name);
            if (property is null && member.Member.DeclaringType is { } declaringType)
            {
                foreach (IReadOnlyEntityType derivedType in entityType.GetDerivedTypes())
                {
                    if (derivedType.ClrType == declaringType)
                    {
                        property = derivedType.FindProperty(name);
                        break;
                    }
                }
            }

            if (string.Equals(name, pkPropName, StringComparison.Ordinal))
            {
                columnName = nameof(ITableEntity.PartitionKey);
            }
            else if (string.Equals(name, rkPropName, StringComparison.Ordinal))
            {
                columnName = nameof(ITableEntity.RowKey);
            }
            else
            {
                columnName = name;
            }

            return true;
        }

        columnName = null;
        property = null;
        return false;
    }

    private static bool TryEvaluateValue(Expression expression, out object? value)
        => ExpressionEvaluator.TryGetValue(UnwrapConvert(expression), out value);

    private static Expression UnwrapConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked or ExpressionType.TypeAs } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }

    private static object? ConvertForProvider(object? value, IReadOnlyProperty? property)
    {
        if (property is null)
        {
            return value;
        }

        if (value is not null)
        {
            Type targetType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (targetType.IsEnum && value.GetType() != targetType)
            {
                value = Enum.ToObject(targetType, value);
            }
        }

        ValueConverter? converter = property.GetValueConverter() ?? property.FindTypeMapping()?.Converter;
        if (converter is null)
        {
            return value;
        }

        return value is null && !converter.ConvertsNulls
            ? null
            : converter.ConvertToProvider(value);
    }

    private static bool TryGetComparisonOperator(ExpressionType nodeType, out string op)
    {
        switch (nodeType)
        {
            case ExpressionType.Equal:
                op = "eq";
                return true;
            case ExpressionType.NotEqual:
                op = "ne";
                return true;
            case ExpressionType.GreaterThan:
                op = "gt";
                return true;
            case ExpressionType.GreaterThanOrEqual:
                op = "ge";
                return true;
            case ExpressionType.LessThan:
                op = "lt";
                return true;
            case ExpressionType.LessThanOrEqual:
                op = "le";
                return true;
            default:
                op = string.Empty;
                return false;
        }
    }

    private static string FlipComparisonOperator(string op)
        => op switch
        {
            "gt" => "lt",
            "ge" => "le",
            "lt" => "gt",
            "le" => "ge",
            _ => op,
        };

    private static void AppendODataLiteral(object? value, StringBuilder builder)
    {
        switch (value)
        {
            case null:
                builder.Append("null");
                break;

            case string str:
                builder.Append('\'');
                builder.Append(str.Replace("'", "''", StringComparison.Ordinal));
                builder.Append('\'');
                break;

            case bool b:
                builder.Append(b ? "true" : "false");
                break;

            case int i:
                builder.Append(i.ToString(CultureInfo.InvariantCulture));
                break;

            case long l:
                builder.Append(l.ToString(CultureInfo.InvariantCulture));
                builder.Append('L');
                break;

            case double d:
                if (double.IsNaN(d))
                {
                    builder.Append("NaN");
                }
                else if (double.IsPositiveInfinity(d))
                {
                    builder.Append("INF");
                }
                else if (double.IsNegativeInfinity(d))
                {
                    builder.Append("-INF");
                }
                else
                {
                    string formatted = d.ToString("R", CultureInfo.InvariantCulture);
                    builder.Append(formatted);
                    if (!formatted.Contains('.', StringComparison.Ordinal)
                        && !formatted.Contains('E', StringComparison.Ordinal)
                        && !formatted.Contains('e', StringComparison.Ordinal))
                    {
                        builder.Append(".0");
                    }
                }

                break;

            case DateTime dt:
                DateTime utc = dt.Kind == DateTimeKind.Unspecified
                    ? DateTime.SpecifyKind(dt, DateTimeKind.Utc)
                    : dt.ToUniversalTime();
                builder.Append("datetime'");
                builder.Append(utc.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
                builder.Append('\'');
                break;

            case DateTimeOffset dto:
                builder.Append("datetime'");
                builder.Append(dto.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture));
                builder.Append('\'');
                break;

            case Guid guid:
                builder.Append("guid'");
                builder.Append(guid.ToString("D", CultureInfo.InvariantCulture));
                builder.Append('\'');
                break;

            case byte[] bytes:
                builder.Append("X'");
                builder.Append(Convert.ToHexString(bytes));
                builder.Append('\'');
                break;

            case BinaryData binaryData:
                builder.Append("X'");
                builder.Append(Convert.ToHexString(binaryData.ToArray()));
                builder.Append('\'');
                break;

            case ETag etag:
                builder.Append('\'');
                builder.Append(etag.ToString().Replace("'", "''", StringComparison.Ordinal));
                builder.Append('\'');
                break;

            default:
                throw new NotSupportedException($"Value of type '{value.GetType().FullName}' cannot be formatted as an Azure Table Storage OData literal.");
        }
    }
}
