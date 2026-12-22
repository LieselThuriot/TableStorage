using System.Linq.Expressions;
using System.Reflection;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;

namespace TableStorage.EntityFrameworkCore.Query.Internal;

public sealed class TableStorageQueryableMethodTranslatingExpressionVisitor : QueryableMethodTranslatingExpressionVisitor
{
    public TableStorageQueryableMethodTranslatingExpressionVisitor(
        QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext)
        : base(dependencies, queryCompilationContext, subquery: false)
    {
    }

    private TableStorageQueryableMethodTranslatingExpressionVisitor(
        QueryableMethodTranslatingExpressionVisitorDependencies dependencies,
        QueryCompilationContext queryCompilationContext,
        bool subquery)
        : base(dependencies, queryCompilationContext, subquery)
    {
    }

    protected override QueryableMethodTranslatingExpressionVisitor CreateSubqueryVisitor()
        => new TableStorageQueryableMethodTranslatingExpressionVisitor(Dependencies, QueryCompilationContext, subquery: true);

    protected override ShapedQueryExpression CreateShapedQueryExpression(IEntityType entityType)
    {
        ArgumentNullException.ThrowIfNull(entityType);

        TableStorageQueryExpression queryExpression = new(entityType);
        StructuralTypeShaperExpression shaperExpression = new(entityType, queryExpression.EntityParameter, nullable: false);
        return new ShapedQueryExpression(queryExpression, shaperExpression);
    }

    protected override ShapedQueryExpression? TranslateWhere(ShapedQueryExpression source, LambdaExpression predicate)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(predicate);

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;

        if (queryExpression.Limit is not null)
        {
            throw new InvalidOperationException(
                "Azure Table/Blob Storage does not support server-side filtering ('Where') after 'Take'. Switch to client-side evaluation by calling '.AsEnumerable()' after 'Take'.");
        }

        Expression body = ReplacingExpressionVisitor.Replace(predicate.Parameters[0], source.ShaperExpression, predicate.Body);
        PredicateNormalizingVisitor normalizer = new(queryExpression.EntityType, queryExpression.EntityParameter);
        Expression normalizedBody = normalizer.Visit(body);

        queryExpression.ApplyPredicate(Expression.Lambda(normalizedBody, queryExpression.EntityParameter));
        return source;
    }

    protected override ShapedQueryExpression TranslateSelect(ShapedQueryExpression source, LambdaExpression selector)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(selector);

        if (selector.Body == selector.Parameters[0])
        {
            return source;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        Expression newShaper = ReplacingExpressionVisitor.Replace(selector.Parameters[0], source.ShaperExpression, selector.Body);

        SelectedColumnsAnalyzer analyzer = new(queryExpression.EntityType);
        analyzer.Visit(newShaper);

        if (analyzer.CanOptimize && analyzer.Columns.Count > 0)
        {
            analyzer.EnsureDiscriminatorColumn();
            queryExpression.ApplySelectedColumns(analyzer.Columns);
        }
        else
        {
            queryExpression.ApplySelectedColumns(null);
        }

        return source.UpdateShaperExpression(newShaper);
    }

    protected override ShapedQueryExpression? TranslateTake(ShapedQueryExpression source, Expression count)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(count);

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplyLimit(count);
        return source;
    }

    protected override ShapedQueryExpression? TranslateFirstOrDefault(
        ShapedQueryExpression source,
        LambdaExpression? predicate,
        Type returnType,
        bool returnDefault)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (predicate is not null)
        {
            source = TranslateWhere(source, predicate)!;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplyLimit(Expression.Constant(1));

        return UpdateSingleResult(source, returnType, returnDefault);
    }

    protected override ShapedQueryExpression? TranslateSingleOrDefault(
        ShapedQueryExpression source,
        LambdaExpression? predicate,
        Type returnType,
        bool returnDefault)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (predicate is not null)
        {
            source = TranslateWhere(source, predicate)!;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplyLimit(Expression.Constant(2));

        return UpdateSingleResult(source, returnType, returnDefault);
    }

    protected override ShapedQueryExpression? TranslateAny(ShapedQueryExpression source, LambdaExpression? predicate)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (predicate is not null)
        {
            source = TranslateWhere(source, predicate)!;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplyLimit(Expression.Constant(1));
        queryExpression.ApplySelectedColumns([nameof(ITableEntity.PartitionKey)]);
        queryExpression.ApplyTerminalOperator(TableStorageTerminalOperator.Any);

        return source
            .UpdateShaperExpression(Expression.Constant(false))
            .UpdateResultCardinality(ResultCardinality.Single);
    }

    protected override ShapedQueryExpression? TranslateCount(ShapedQueryExpression source, LambdaExpression? predicate)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (predicate is not null)
        {
            source = TranslateWhere(source, predicate)!;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplySelectedColumns([nameof(ITableEntity.PartitionKey)]);
        queryExpression.ApplyTerminalOperator(TableStorageTerminalOperator.Count);

        return source
            .UpdateShaperExpression(Expression.Constant(0))
            .UpdateResultCardinality(ResultCardinality.Single);
    }

    protected override ShapedQueryExpression? TranslateLongCount(ShapedQueryExpression source, LambdaExpression? predicate)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (predicate is not null)
        {
            source = TranslateWhere(source, predicate)!;
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;
        queryExpression.ApplySelectedColumns([nameof(ITableEntity.PartitionKey)]);
        queryExpression.ApplyTerminalOperator(TableStorageTerminalOperator.LongCount);

        return source
            .UpdateShaperExpression(Expression.Constant(0L))
            .UpdateResultCardinality(ResultCardinality.Single);
    }

    protected override ShapedQueryExpression? TranslateAll(ShapedQueryExpression source, LambdaExpression predicate)
        => ThrowUnsupported("All");

    protected override ShapedQueryExpression? TranslateAverage(ShapedQueryExpression source, LambdaExpression? selector, Type resultType)
        => ThrowUnsupported("Average");

    protected override ShapedQueryExpression? TranslateCast(ShapedQueryExpression source, Type castType)
        => ThrowUnsupported("Cast");

    protected override ShapedQueryExpression? TranslateConcat(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => ThrowUnsupported("Concat");

    protected override ShapedQueryExpression? TranslateContains(ShapedQueryExpression source, Expression item)
        => ThrowUnsupported("Contains");

    protected override ShapedQueryExpression? TranslateDefaultIfEmpty(ShapedQueryExpression source, Expression? defaultValue)
        => ThrowUnsupported("DefaultIfEmpty");

    protected override ShapedQueryExpression? TranslateDistinct(ShapedQueryExpression source)
        => ThrowUnsupported("Distinct");

    protected override ShapedQueryExpression? TranslateElementAtOrDefault(ShapedQueryExpression source, Expression index, bool returnDefault)
        => ThrowUnsupported(returnDefault ? "ElementAtOrDefault" : "ElementAt");

    protected override ShapedQueryExpression? TranslateExcept(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => ThrowUnsupported("Except");

    protected override ShapedQueryExpression? TranslateGroupBy(
        ShapedQueryExpression source,
        LambdaExpression keySelector,
        LambdaExpression? elementSelector,
        LambdaExpression? resultSelector)
        => ThrowUnsupported("GroupBy");

    protected override ShapedQueryExpression? TranslateGroupJoin(
        ShapedQueryExpression outer,
        ShapedQueryExpression inner,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("GroupJoin");

    protected override ShapedQueryExpression? TranslateIntersect(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => ThrowUnsupported("Intersect");

    protected override ShapedQueryExpression? TranslateJoin(
        ShapedQueryExpression outer,
        ShapedQueryExpression inner,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("Join");

    protected override ShapedQueryExpression? TranslateLeftJoin(
        ShapedQueryExpression outer,
        ShapedQueryExpression inner,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("LeftJoin");

    protected override ShapedQueryExpression? TranslateRightJoin(
        ShapedQueryExpression outer,
        ShapedQueryExpression inner,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("RightJoin");

    protected override ShapedQueryExpression? TranslateFullJoin(
        ShapedQueryExpression outer,
        ShapedQueryExpression inner,
        LambdaExpression outerKeySelector,
        LambdaExpression innerKeySelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("FullJoin");

    protected override ShapedQueryExpression? TranslateLastOrDefault(
        ShapedQueryExpression source,
        LambdaExpression? predicate,
        Type returnType,
        bool returnDefault)
        => ThrowUnsupported(returnDefault ? "LastOrDefault" : "Last");

    protected override ShapedQueryExpression? TranslateMax(ShapedQueryExpression source, LambdaExpression? selector, Type resultType)
        => ThrowUnsupported("Max");

    protected override ShapedQueryExpression? TranslateMin(ShapedQueryExpression source, LambdaExpression? selector, Type resultType)
        => ThrowUnsupported("Min");

    protected override ShapedQueryExpression? TranslateOfType(ShapedQueryExpression source, Type resultType)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(resultType);

        if (source.ShaperExpression is not StructuralTypeShaperExpression shaper
            || shaper.StructuralType is not IEntityType sourceEntityType)
        {
            return ThrowUnsupported("OfType");
        }

        if (resultType.IsAssignableFrom(sourceEntityType.ClrType))
        {
            Expression updatedShaper = shaper.Type == resultType
                ? shaper
                : Expression.Convert(shaper, resultType);
            return source.UpdateShaperExpression(updatedShaper);
        }

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)source.QueryExpression;

        IEntityType derivedEntityType = queryExpression.EntityType
            .GetDerivedTypesInclusive()
            .FirstOrDefault(t => t.ClrType == resultType)
            ?? throw new InvalidOperationException(
                $"The type '{resultType.Name}' is not part of the entity hierarchy rooted at '{queryExpression.EntityType.GetRootType().DisplayName()}'.");

        queryExpression.ApplyOfType(derivedEntityType);
        StructuralTypeShaperExpression derivedShaper = new(derivedEntityType, queryExpression.EntityParameter, nullable: false);
        return source.UpdateShaperExpression(derivedShaper);
    }

    protected override ShapedQueryExpression? TranslateOrderBy(ShapedQueryExpression source, LambdaExpression keySelector, bool ascending)
        => ThrowUnsupported(ascending ? "OrderBy" : "OrderByDescending");

    protected override ShapedQueryExpression? TranslateReverse(ShapedQueryExpression source)
        => ThrowUnsupported("Reverse");

    protected override ShapedQueryExpression? TranslateSelectMany(
        ShapedQueryExpression source,
        LambdaExpression collectionSelector,
        LambdaExpression resultSelector)
        => ThrowUnsupported("SelectMany");

    protected override ShapedQueryExpression? TranslateSelectMany(ShapedQueryExpression source, LambdaExpression selector)
        => ThrowUnsupported("SelectMany");

    protected override ShapedQueryExpression? TranslateSkip(ShapedQueryExpression source, Expression count)
        => ThrowUnsupported("Skip");

    protected override ShapedQueryExpression? TranslateSkipWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => ThrowUnsupported("SkipWhile");

    protected override ShapedQueryExpression? TranslateSum(ShapedQueryExpression source, LambdaExpression? selector, Type resultType)
        => ThrowUnsupported("Sum");

    protected override ShapedQueryExpression? TranslateTakeWhile(ShapedQueryExpression source, LambdaExpression predicate)
        => ThrowUnsupported("TakeWhile");

    protected override ShapedQueryExpression? TranslateThenBy(ShapedQueryExpression source, LambdaExpression keySelector, bool ascending)
        => ThrowUnsupported(ascending ? "ThenBy" : "ThenByDescending");

    protected override ShapedQueryExpression? TranslateUnion(ShapedQueryExpression source1, ShapedQueryExpression source2)
        => ThrowUnsupported("Union");

    private static ShapedQueryExpression UpdateSingleResult(ShapedQueryExpression source, Type returnType, bool returnDefault)
    {
        Expression shaper = source.ShaperExpression;
        if (shaper.Type != returnType)
        {
            shaper = Expression.Convert(shaper, returnType);
        }

        return source
            .UpdateShaperExpression(shaper)
            .UpdateResultCardinality(returnDefault ? ResultCardinality.SingleOrDefault : ResultCardinality.Single);
    }

    private static ShapedQueryExpression ThrowUnsupported(string operatorName)
        => throw new InvalidOperationException(
            $"Azure Table/Blob Storage does not support server-side '{operatorName}'. Switch to client-side evaluation by calling '.AsEnumerable()' before '{operatorName}'.");

    internal static bool TryRewriteEFProperty(
        MethodCallExpression node,
        IEntityType entityType,
        Expression visitedEntity,
        out Expression? rewritten)
    {
        if (node.Method.DeclaringType == typeof(EF)
            && string.Equals(node.Method.Name, nameof(EF.Property), StringComparison.Ordinal)
            && node.Arguments.Count == 2
            && node.Arguments[1] is ConstantExpression { Value: string propertyName })
        {
            IProperty? property = entityType.FindProperty(propertyName);
            PropertyInfo? clrProperty = property?.PropertyInfo ?? entityType.ClrType.GetProperty(propertyName);
            if (clrProperty is not null)
            {
                Expression target = visitedEntity.Type == entityType.ClrType
                    ? visitedEntity
                    : Expression.Convert(visitedEntity, entityType.ClrType);

                Expression access = Expression.Property(target, clrProperty);
                if (access.Type != node.Type)
                {
                    access = Expression.Convert(access, node.Type);
                }

                rewritten = access;
                return true;
            }
        }

        rewritten = null;
        return false;
    }

    private sealed class PredicateNormalizingVisitor(IEntityType entityType, ParameterExpression entityParameter) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
            {
                return entityParameter;
            }

            return base.VisitExtension(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EF)
                && string.Equals(node.Method.Name, nameof(EF.Property), StringComparison.Ordinal)
                && node.Arguments.Count == 2)
            {
                Expression visitedTarget = Visit(node.Arguments[0]);
                if (TryRewriteEFProperty(node, entityType, visitedTarget, out Expression? rewritten))
                {
                    return rewritten!;
                }
            }

            return base.VisitMethodCall(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            Expression? visitedExpression = Visit(node.Expression);

            if (visitedExpression is NewExpression { Members: not null } newExpr)
            {
                for (int i = 0; i < newExpr.Members.Count; i++)
                {
                    if (string.Equals(newExpr.Members[i].Name, node.Member.Name, StringComparison.Ordinal))
                    {
                        return newExpr.Arguments[i];
                    }
                }
            }

            if (visitedExpression is MemberInitExpression memberInit)
            {
                foreach (MemberBinding binding in memberInit.Bindings)
                {
                    if (binding is MemberAssignment assignment
                        && string.Equals(assignment.Member.Name, node.Member.Name, StringComparison.Ordinal))
                    {
                        return assignment.Expression;
                    }
                }
            }

            return node.Update(visitedExpression);
        }
    }

    private sealed class SelectedColumnsAnalyzer(IEntityType entityType) : ExpressionVisitor
    {
        private readonly string _pkPropName = entityType.GetPartitionKeyPropertyName();
        private readonly string _rkPropName = entityType.GetRowKeyPropertyName();

        public bool CanOptimize { get; private set; } = true;

        public HashSet<string> Columns { get; } = [with(StringComparer.Ordinal)];

        public void EnsureDiscriminatorColumn()
        {
            if (!CanOptimize || !entityType.IsTphHierarchy())
            {
                return;
            }

            IReadOnlyProperty? discriminatorProperty = entityType.FindDiscriminatorProperty();
            if (discriminatorProperty is null)
            {
                return;
            }

            string discriminatorName = discriminatorProperty.Name;
            if (string.Equals(discriminatorName, _pkPropName, StringComparison.Ordinal)
                || string.Equals(discriminatorName, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
            {
                Columns.Add(nameof(ITableEntity.PartitionKey));
            }
            else if (string.Equals(discriminatorName, _rkPropName, StringComparison.Ordinal)
                || string.Equals(discriminatorName, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
            {
                Columns.Add(nameof(ITableEntity.RowKey));
            }
            else
            {
                Columns.Add(discriminatorName);
            }
        }

        protected override Expression VisitExtension(Expression node)
        {
            if (node is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
            {
                // The full entity instance is referenced directly (not via a property read), so we must fetch all columns.
                CanOptimize = false;
                return node;
            }

            return base.VisitExtension(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
            {
                AddColumn(node.Member.Name);
                return node;
            }

            if (node.Expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: StructuralTypeShaperExpression convertedShaper }
                && ReferenceEquals(convertedShaper.StructuralType, entityType))
            {
                AddColumn(node.Member.Name);
                return node;
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EF)
                && string.Equals(node.Method.Name, nameof(EF.Property), StringComparison.Ordinal)
                && node.Arguments.Count == 2
                && node.Arguments[1] is ConstantExpression { Value: string propertyName }
                && UnwrapShaper(node.Arguments[0]) is { } shaper
                && ReferenceEquals(shaper.StructuralType, entityType))
            {
                AddColumn(propertyName);
                return node;
            }

            return base.VisitMethodCall(node);
        }

        private void AddColumn(string propertyName)
        {
            if (string.Equals(propertyName, _pkPropName, StringComparison.Ordinal))
            {
                Columns.Add(nameof(ITableEntity.PartitionKey));
            }
            else if (string.Equals(propertyName, _rkPropName, StringComparison.Ordinal))
            {
                Columns.Add(nameof(ITableEntity.RowKey));
            }
            else if (entityType.FindProperty(propertyName) is not null
                || string.Equals(propertyName, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal)
                || string.Equals(propertyName, nameof(ITableEntity.RowKey), StringComparison.Ordinal)
                || string.Equals(propertyName, nameof(ITableEntity.ETag), StringComparison.Ordinal)
                || string.Equals(propertyName, nameof(ITableEntity.Timestamp), StringComparison.Ordinal))
            {
                Columns.Add(propertyName);
            }
            else
            {
                CanOptimize = false;
            }
        }

        private static StructuralTypeShaperExpression? UnwrapShaper(Expression expression)
        {
            while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
            {
                expression = unary.Operand;
            }

            return expression as StructuralTypeShaperExpression;
        }
    }
}
