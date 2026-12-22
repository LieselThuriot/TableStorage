using System.Linq.Expressions;
using System.Reflection;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace TableStorage.EntityFrameworkCore.Query.Internal;

public enum TableStorageTerminalOperator
{
    None = 0,
    Any = 1,
    Count = 2,
    LongCount = 3,
}

public sealed class TableStorageQueryExpression : Expression, IPrintableExpression
{
    private static readonly MethodInfo s_mathMinMethod = typeof(Math).GetMethod(nameof(Math.Min), [typeof(int), typeof(int)])!;
    private Type _type;

    public TableStorageQueryExpression(IEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        EntityType = entityType;
        EntityParameter = Parameter(entityType.ClrType, "e");
        _type = typeof(IEnumerable<>).MakeGenericType(entityType.ClrType);
    }

    private TableStorageQueryExpression(
        IEntityType entityType,
        ParameterExpression entityParameter,
        LambdaExpression? predicate,
        Expression? limit,
        HashSet<string>? selectedColumns,
        TableStorageTerminalOperator terminalOperator)
    {
        EntityType = entityType;
        EntityParameter = entityParameter;
        _type = typeof(IEnumerable<>).MakeGenericType(entityType.ClrType);
        Predicate = predicate;
        Limit = limit;
        SelectedColumns = selectedColumns;
        TerminalOperator = terminalOperator;
    }

    public IEntityType EntityType { get; private set; }

    public ParameterExpression EntityParameter { get; private set; }

    public LambdaExpression? Predicate { get; private set; }

    public Expression? Limit { get; private set; }

    public HashSet<string>? SelectedColumns { get; private set; }

    public TableStorageTerminalOperator TerminalOperator { get; private set; }

    public override ExpressionType NodeType => ExpressionType.Extension;

    public override Type Type => _type;

    public void ApplyOfType(IEntityType derivedEntityType)
    {
        ArgumentNullException.ThrowIfNull(derivedEntityType);

        if (ReferenceEquals(EntityType, derivedEntityType))
        {
            return;
        }

        ParameterExpression oldParameter = EntityParameter;
        ParameterExpression newParameter = Parameter(derivedEntityType.ClrType, oldParameter.Name);

        EntityType = derivedEntityType;
        EntityParameter = newParameter;
        _type = typeof(IEnumerable<>).MakeGenericType(derivedEntityType.ClrType);

        if (Predicate is not null)
        {
            Expression body = ReplacingExpressionVisitor.Replace(oldParameter, newParameter, Predicate.Body);
            Predicate = Lambda(body, newParameter);
        }
    }

    public void ApplyPredicate(LambdaExpression predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        Expression body = ReplacingExpressionVisitor.Replace(predicate.Parameters[0], EntityParameter, predicate.Body);

        if (Predicate is null)
        {
            Predicate = Lambda(body, EntityParameter);
        }
        else
        {
            Predicate = Lambda(AndAlso(Predicate.Body, body), EntityParameter);
        }
    }

    public void ApplyLimit(Expression limit)
    {
        ArgumentNullException.ThrowIfNull(limit);

        if (Limit is null)
        {
            Limit = limit;
            return;
        }

        if (Limit is ConstantExpression { Value: int existing } && limit is ConstantExpression { Value: int next })
        {
            Limit = Constant(Math.Min(existing, next));
            return;
        }

        Limit = Call(s_mathMinMethod, Limit, limit);
    }

    public void ApplySelectedColumns(HashSet<string>? columns)
        => SelectedColumns = columns;

    public void ApplyTerminalOperator(TableStorageTerminalOperator terminalOperator)
        => TerminalOperator = terminalOperator;

    protected override Expression VisitChildren(ExpressionVisitor visitor)
    {
        ArgumentNullException.ThrowIfNull(visitor);

        LambdaExpression? visitedPredicate = Predicate is not null
            ? visitor.VisitAndConvert(Predicate, nameof(VisitChildren))
            : null;
        Expression? visitedLimit = Limit is not null
            ? visitor.Visit(Limit)
            : null;

        if (!ReferenceEquals(visitedPredicate, Predicate) || !ReferenceEquals(visitedLimit, Limit))
        {
            return new TableStorageQueryExpression(
                EntityType,
                EntityParameter,
                visitedPredicate,
                visitedLimit,
                SelectedColumns,
                TerminalOperator);
        }

        return this;
    }

    public void Print(ExpressionPrinter expressionPrinter)
    {
        ArgumentNullException.ThrowIfNull(expressionPrinter);

        expressionPrinter.Append($"TableStorageQuery({EntityType.DisplayName()})");

        if (Predicate is not null)
        {
            expressionPrinter.Append(".Where(");
            expressionPrinter.Visit(Predicate);
            expressionPrinter.Append(")");
        }

        if (Limit is not null)
        {
            expressionPrinter.Append(".Take(");
            expressionPrinter.Visit(Limit);
            expressionPrinter.Append(")");
        }

        if (SelectedColumns is { Count: > 0 })
        {
            expressionPrinter.Append($".Select({string.Join(", ", SelectedColumns)})");
        }

        if (TerminalOperator != TableStorageTerminalOperator.None)
        {
            expressionPrinter.Append($".{TerminalOperator}()");
        }
    }
}
