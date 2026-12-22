using System.Linq.Expressions;
using System.Reflection;
using System.Runtime.CompilerServices;
using Azure.Data.Tables;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Internal;
using Microsoft.EntityFrameworkCore.Query;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Visitors;

namespace TableStorage.EntityFrameworkCore.Query.Internal;

public sealed class TableStorageShapedQueryCompilingExpressionVisitor(
    ShapedQueryCompilingExpressionVisitorDependencies dependencies,
    QueryCompilationContext queryCompilationContext)
    : ShapedQueryCompilingExpressionVisitor(dependencies, queryCompilationContext)
{
    private static readonly PropertyInfo s_parametersProperty = typeof(QueryContext).GetProperty(nameof(QueryContext.Parameters))!;
    private static readonly PropertyInfo s_dictionaryIndexer = typeof(Dictionary<string, object?>).GetProperty("Item")!;

    private static readonly MethodInfo s_executeQueryAsyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteQueryAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeQuerySyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteQuerySync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeAnyAsyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteAnyAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeAnySyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteAnySync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeCountAsyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteCountAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeCountSyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteCountSync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeLongCountAsyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteLongCountAsync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_executeLongCountSyncMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(ExecuteLongCountSync), BindingFlags.NonPublic | BindingFlags.Static)!;

    private static readonly MethodInfo s_trackEntityMethod = typeof(TableStorageShapedQueryCompilingExpressionVisitor)
        .GetMethod(nameof(TrackEntity), BindingFlags.NonPublic | BindingFlags.Static)!;

    protected override Expression VisitShapedQuery(ShapedQueryExpression shapedQueryExpression)
    {
        ArgumentNullException.ThrowIfNull(shapedQueryExpression);

        TableStorageQueryExpression queryExpression = (TableStorageQueryExpression)shapedQueryExpression.QueryExpression;
        IEntityType entityType = queryExpression.EntityType;
        Type entityClrType = entityType.ClrType;
        bool isAsync = QueryCompilationContext.IsAsync;

        Func<QueryContext, int?>? limitEvaluator = CompileLimitEvaluator(queryExpression.Limit);
        string[]? selectedColumns = queryExpression.SelectedColumns is { Count: > 0 }
            ? [.. queryExpression.SelectedColumns]
            : null;

        Expression queryContextExpr = Expression.Convert(
            QueryCompilationContext.QueryContextParameter,
            typeof(TableStorageQueryContext));

        switch (queryExpression.TerminalOperator)
        {
            case TableStorageTerminalOperator.Any:
                {
                    MethodInfo method = (isAsync ? s_executeAnyAsyncMethod : s_executeAnySyncMethod)
                        .MakeGenericMethod(entityClrType);

                    return Expression.Call(
                        method,
                        queryContextExpr,
                        Expression.Constant(entityType),
                        Expression.Constant(queryExpression.Predicate, typeof(LambdaExpression)),
                        Expression.Constant(limitEvaluator, typeof(Func<QueryContext, int?>)),
                        Expression.Constant(selectedColumns, typeof(string[])));
                }

            case TableStorageTerminalOperator.Count:
                {
                    MethodInfo method = (isAsync ? s_executeCountAsyncMethod : s_executeCountSyncMethod)
                        .MakeGenericMethod(entityClrType);

                    return Expression.Call(
                        method,
                        queryContextExpr,
                        Expression.Constant(entityType),
                        Expression.Constant(queryExpression.Predicate, typeof(LambdaExpression)),
                        Expression.Constant(limitEvaluator, typeof(Func<QueryContext, int?>)),
                        Expression.Constant(selectedColumns, typeof(string[])));
                }

            case TableStorageTerminalOperator.LongCount:
                {
                    MethodInfo method = (isAsync ? s_executeLongCountAsyncMethod : s_executeLongCountSyncMethod)
                        .MakeGenericMethod(entityClrType);

                    return Expression.Call(
                        method,
                        queryContextExpr,
                        Expression.Constant(entityType),
                        Expression.Constant(queryExpression.Predicate, typeof(LambdaExpression)),
                        Expression.Constant(limitEvaluator, typeof(Func<QueryContext, int?>)),
                        Expression.Constant(selectedColumns, typeof(string[])));
                }

            default:
                {
                    Type resultType = shapedQueryExpression.ShaperExpression.Type;
                    bool isTracking = QueryCompilationContext.QueryTrackingBehavior == QueryTrackingBehavior.TrackAll;

                    Delegate shaper = CompileShaper(shapedQueryExpression.ShaperExpression, entityType, resultType, isTracking);
                    Type shaperDelegateType = typeof(Func<,,>).MakeGenericType(typeof(QueryContext), entityClrType, resultType);

                    MethodInfo method = (isAsync ? s_executeQueryAsyncMethod : s_executeQuerySyncMethod)
                        .MakeGenericMethod(entityClrType, resultType);

                    return Expression.Call(
                        method,
                        queryContextExpr,
                        Expression.Constant(entityType),
                        Expression.Constant(queryExpression.Predicate, typeof(LambdaExpression)),
                        Expression.Constant(limitEvaluator, typeof(Func<QueryContext, int?>)),
                        Expression.Constant(selectedColumns, typeof(string[])),
                        Expression.Constant(shaper, shaperDelegateType));
                }
        }
    }

    private static Func<QueryContext, int?>? CompileLimitEvaluator(Expression? limitExpression)
    {
        if (limitExpression is null)
        {
            return null;
        }

        if (limitExpression is ConstantExpression { Value: int constantLimit })
        {
            return _ => constantLimit;
        }

        ParameterExpression queryContextParam = Expression.Parameter(typeof(QueryContext), "qc");
        QueryParameterRewritingVisitor rewriter = new(queryContextParam);
        Expression rewritten = rewriter.Visit(limitExpression);

        if (rewritten.Type != typeof(int?))
        {
            rewritten = Expression.Convert(rewritten, typeof(int?));
        }

        return Expression.Lambda<Func<QueryContext, int?>>(rewritten, queryContextParam).Compile();
    }

    private static Delegate CompileShaper(
        Expression shaperExpression,
        IEntityType entityType,
        Type resultType,
        bool isTracking)
    {
        ParameterExpression queryContextParam = Expression.Parameter(typeof(QueryContext), "qc");
        ParameterExpression entityParam = Expression.Parameter(entityType.ClrType, "entity");

        ShaperCompilingVisitor visitor = new(entityType, queryContextParam, entityParam, isTracking);
        Expression body = visitor.Visit(shaperExpression);

        if (body.Type != resultType)
        {
            body = Expression.Convert(body, resultType);
        }

        Type delegateType = typeof(Func<,,>).MakeGenericType(typeof(QueryContext), entityType.ClrType, resultType);
        return Expression.Lambda(delegateType, body, queryContextParam, entityParam).Compile();
    }

    private static async IAsyncEnumerable<TResult> ExecuteQueryAsync<TEntity, TResult>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns,
        Func<QueryContext, TEntity, TResult> shaper)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = await backend.ExecutePointReadAsync<TEntity>(entityType, pk!, rk!, selectedColumns, queryContext.CancellationToken);
            if (entity is not null)
            {
                yield return shaper(queryContext, entity);
            }

            yield break;
        }

        await foreach (TEntity entity in backend.ExecuteQueryAsync(entityType, runtimeFilter, limit, selectedColumns, queryContext.CancellationToken))
        {
            yield return shaper(queryContext, entity);
        }
    }

    private static IEnumerable<TResult> ExecuteQuerySync<TEntity, TResult>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns,
        Func<QueryContext, TEntity, TResult> shaper)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = backend.ExecutePointRead<TEntity>(entityType, pk!, rk!, selectedColumns);
            if (entity is not null)
            {
                yield return shaper(queryContext, entity);
            }

            yield break;
        }

        foreach (TEntity entity in backend.ExecuteQuery(entityType, runtimeFilter, limit, selectedColumns))
        {
            yield return shaper(queryContext, entity);
        }
    }

    private static async IAsyncEnumerable<bool> ExecuteAnyAsync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return false;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = await backend.ExecutePointReadAsync<TEntity>(entityType, pk!, rk!, selectedColumns, queryContext.CancellationToken);
            yield return entity is not null;
            yield break;
        }

        await foreach (TEntity _ in backend.ExecuteQueryAsync(entityType, runtimeFilter, 1, selectedColumns, queryContext.CancellationToken))
        {
            yield return true;
            yield break;
        }

        yield return false;
    }

    private static IEnumerable<bool> ExecuteAnySync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return false;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = backend.ExecutePointRead<TEntity>(entityType, pk!, rk!, selectedColumns);
            yield return entity is not null;
            yield break;
        }

        foreach (TEntity _ in backend.ExecuteQuery(entityType, runtimeFilter, 1, selectedColumns))
        {
            yield return true;
            yield break;
        }

        yield return false;
    }

    private static async IAsyncEnumerable<int> ExecuteCountAsync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return 0;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = await backend.ExecutePointReadAsync<TEntity>(entityType, pk!, rk!, selectedColumns, queryContext.CancellationToken);
            yield return entity is not null ? 1 : 0;
            yield break;
        }

        int count = 0;
        await foreach (TEntity _ in backend.ExecuteQueryAsync(entityType, runtimeFilter, limit, selectedColumns, queryContext.CancellationToken))
        {
            checked
            {
                count++;
            }
        }

        yield return count;
    }

    private static IEnumerable<int> ExecuteCountSync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return 0;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = backend.ExecutePointRead<TEntity>(entityType, pk!, rk!, selectedColumns);
            yield return entity is not null ? 1 : 0;
            yield break;
        }

        int count = 0;
        foreach (TEntity _ in backend.ExecuteQuery(entityType, runtimeFilter, limit, selectedColumns))
        {
            checked
            {
                count++;
            }
        }

        yield return count;
    }

    private static async IAsyncEnumerable<long> ExecuteLongCountAsync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return 0L;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = await backend.ExecutePointReadAsync<TEntity>(entityType, pk!, rk!, selectedColumns, queryContext.CancellationToken);
            yield return entity is not null ? 1L : 0L;
            yield break;
        }

        long count = 0L;
        await foreach (TEntity _ in backend.ExecuteQueryAsync(entityType, runtimeFilter, limit, selectedColumns, queryContext.CancellationToken))
        {
            checked
            {
                count++;
            }
        }

        yield return count;
    }

    private static IEnumerable<long> ExecuteLongCountSync<TEntity>(
        TableStorageQueryContext queryContext,
        IEntityType entityType,
        LambdaExpression? predicate,
        Func<QueryContext, int?>? limitEvaluator,
        string[]? selectedColumns)
        where TEntity : class
    {
        int? limit = limitEvaluator?.Invoke(queryContext);
        if (limit <= 0)
        {
            yield return 0L;
            yield break;
        }

        IStorageBackend backend = queryContext.GetBackend(entityType);
        Expression<Func<TEntity, bool>>? runtimeFilter = SubstituteParameters<TEntity>(predicate, queryContext);

        if (runtimeFilter is not null && TryExtractPointReadKeys(entityType, runtimeFilter, out string? pk, out string? rk))
        {
            TEntity? entity = backend.ExecutePointRead<TEntity>(entityType, pk!, rk!, selectedColumns);
            yield return entity is not null ? 1L : 0L;
            yield break;
        }

        long count = 0L;
        foreach (TEntity _ in backend.ExecuteQuery(entityType, runtimeFilter, limit, selectedColumns))
        {
            checked
            {
                count++;
            }
        }

        yield return count;
    }

#pragma warning disable EF1001 // Internal EF Core API usage required by database provider query tracking.
    private static TEntity TrackEntity<TEntity>(QueryContext queryContext, IEntityType entityType, TEntity entity)
        where TEntity : class
    {
        queryContext.InitializeStateManager(standAlone: false);

        bool isTph = entityType.IsTphHierarchy();
        IEntityType concreteEntityType = isTph
            ? queryContext.Context.Model.FindEntityType(entity.GetType()) ?? entityType
            : entityType;

        IKey? primaryKey = entityType.GetRootType().FindPrimaryKey();
        if (primaryKey is not null)
        {
            IReadOnlyList<IProperty> keyProperties = primaryKey.Properties;
            object[] keyValues = new object[keyProperties.Count];
            for (int i = 0; i < keyProperties.Count; i++)
            {
                keyValues[i] = keyProperties[i].GetGetter().GetClrValue(entity)!;
            }

            InternalEntityEntry? existing = queryContext.TryGetEntry(primaryKey, keyValues, throwOnNullKey: false, out bool hasNullKey);
            if (existing is not null)
            {
                return (TEntity)existing.Entity;
            }

            if (hasNullKey)
            {
                return entity;
            }
        }

        ISnapshot snapshot = concreteEntityType is IRuntimeEntityType { ShadowPropertyCount: > 0 } runtimeEntityType
            ? runtimeEntityType.EmptyShadowValuesFactory()
            : Snapshot.Empty;

        if (isTph
            && concreteEntityType.FindDiscriminatorProperty() is IProperty discriminatorProperty
            && discriminatorProperty.IsShadowProperty())
        {
            snapshot[discriminatorProperty.GetShadowIndex()] = concreteEntityType.GetDiscriminatorValue();
        }

        _ = queryContext.StartTracking(concreteEntityType, entity, in snapshot);
        return entity;
    }
#pragma warning restore EF1001

    private static Expression<Func<TEntity, bool>>? SubstituteParameters<TEntity>(
        LambdaExpression? predicate,
        QueryContext queryContext)
        where TEntity : class
    {
        if (predicate is null)
        {
            return null;
        }

        RuntimeParameterSubstitutingVisitor visitor = new(queryContext.Parameters);
        Expression body = visitor.Visit(predicate.Body);
        ParameterExpression parameter = predicate.Parameters[0];

        return Expression.Lambda<Func<TEntity, bool>>(body, parameter);
    }

    private static bool TryExtractPointReadKeys<TEntity>(
        IEntityType entityType,
        Expression<Func<TEntity, bool>> predicate,
        out string? partitionKey,
        out string? rowKey)
        where TEntity : class
    {
        partitionKey = null;
        rowKey = null;

        if (predicate.Body is not BinaryExpression { NodeType: ExpressionType.AndAlso } andExpr)
        {
            return false;
        }

        ParameterExpression parameter = predicate.Parameters[0];
        string pkPropName = entityType.GetPartitionKeyPropertyName();
        string rkPropName = entityType.GetRowKeyPropertyName();

        if (TryExtractKeyEquality(andExpr.Left, parameter, entityType, pkPropName, rkPropName, out bool leftIsPk, out string? leftValue)
            && TryExtractKeyEquality(andExpr.Right, parameter, entityType, pkPropName, rkPropName, out bool rightIsPk, out string? rightValue)
            && leftIsPk != rightIsPk)
        {
            partitionKey = leftIsPk ? leftValue : rightValue;
            rowKey = leftIsPk ? rightValue : leftValue;
            return partitionKey is not null && rowKey is not null;
        }

        return false;
    }

    private static bool TryExtractKeyEquality(
        Expression expression,
        ParameterExpression parameter,
        IEntityType entityType,
        string pkPropName,
        string rkPropName,
        out bool isPartitionKey,
        out string? value)
    {
        isPartitionKey = false;
        value = null;

        if (expression is not BinaryExpression { NodeType: ExpressionType.Equal } eq)
        {
            return false;
        }

        if (TryMatchKeyMember(eq.Left, parameter, pkPropName, rkPropName, out isPartitionKey)
            && ExpressionEvaluator.TryGetValue(UnwrapConvert(eq.Right), out object? rightObj))
        {
            value = ConvertKeyToProviderString(rightObj, entityType.FindProperty(isPartitionKey ? pkPropName : rkPropName));
            return value is not null;
        }

        if (TryMatchKeyMember(eq.Right, parameter, pkPropName, rkPropName, out isPartitionKey)
            && ExpressionEvaluator.TryGetValue(UnwrapConvert(eq.Left), out object? leftObj))
        {
            value = ConvertKeyToProviderString(leftObj, entityType.FindProperty(isPartitionKey ? pkPropName : rkPropName));
            return value is not null;
        }

        return false;
    }

    private static bool TryMatchKeyMember(
        Expression expression,
        ParameterExpression parameter,
        string pkPropName,
        string rkPropName,
        out bool isPartitionKey)
    {
        Expression unwrapped = UnwrapConvert(expression);
        if (unwrapped is MemberExpression member && UnwrapConvert(member.Expression!) == parameter)
        {
            string name = member.Member.Name;
            if (string.Equals(name, pkPropName, StringComparison.Ordinal) || string.Equals(name, nameof(ITableEntity.PartitionKey), StringComparison.Ordinal))
            {
                isPartitionKey = true;
                return true;
            }

            if (string.Equals(name, rkPropName, StringComparison.Ordinal) || string.Equals(name, nameof(ITableEntity.RowKey), StringComparison.Ordinal))
            {
                isPartitionKey = false;
                return true;
            }
        }

        isPartitionKey = false;
        return false;
    }

    private static string? ConvertKeyToProviderString(object? value, IProperty? property)
    {
        if (value is null)
        {
            return null;
        }

        if (property is not null)
        {
            Type targetType = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
            if (targetType.IsEnum && value.GetType() != targetType)
            {
                value = Enum.ToObject(targetType, value);
            }

            ValueConverter? converter = property.GetValueConverter() ?? property.FindTypeMapping()?.Converter;
            if (converter is not null)
            {
                value = converter.ConvertToProvider(value);
            }
        }

        return value as string;
    }

    private static Expression UnwrapConvert(Expression expression)
    {
        while (expression is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            expression = unary.Operand;
        }

        return expression;
    }

    private sealed class RuntimeParameterSubstitutingVisitor(Dictionary<string, object?> parameters) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is QueryParameterExpression param && parameters.TryGetValue(param.Name, out object? value))
            {
                return Expression.Constant(value, param.Type);
            }

            return base.VisitExtension(node);
        }
    }

    private sealed class QueryParameterRewritingVisitor(ParameterExpression queryContextParam) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is QueryParameterExpression param)
            {
                Expression dict = Expression.Property(queryContextParam, s_parametersProperty);
                Expression lookup = Expression.Property(dict, s_dictionaryIndexer, Expression.Constant(param.Name));
                return Expression.Convert(lookup, param.Type);
            }

            return base.VisitExtension(node);
        }
    }

    private sealed class ShaperCompilingVisitor(
        IEntityType entityType,
        ParameterExpression queryContextParam,
        ParameterExpression entityParam,
        bool isTracking) : ExpressionVisitor
    {
        protected override Expression VisitExtension(Expression node)
        {
            if (node is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
            {
                return isTracking
                    ? Expression.Call(
                        s_trackEntityMethod.MakeGenericMethod(entityType.ClrType),
                        queryContextParam,
                        Expression.Constant(entityType),
                        entityParam)
                    : entityParam;
            }

            if (node is QueryParameterExpression param)
            {
                Expression dict = Expression.Property(queryContextParam, s_parametersProperty);
                Expression lookup = Expression.Property(dict, s_dictionaryIndexer, Expression.Constant(param.Name));
                return Expression.Convert(lookup, param.Type);
            }

            return base.VisitExtension(node);
        }

        protected override Expression VisitMember(MemberExpression node)
        {
            if (node.Expression is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
            {
                return node.Update(entityParam);
            }

            if (node.Expression is UnaryExpression { NodeType: ExpressionType.Convert, Operand: StructuralTypeShaperExpression convertedShaper } unary
                && ReferenceEquals(convertedShaper.StructuralType, entityType))
            {
                return node.Update(unary.Update(entityParam));
            }

            return base.VisitMember(node);
        }

        protected override Expression VisitMethodCall(MethodCallExpression node)
        {
            if (node.Method.DeclaringType == typeof(EF)
                && string.Equals(node.Method.Name, nameof(EF.Property), StringComparison.Ordinal)
                && node.Arguments.Count == 2)
            {
                Expression target = node.Arguments[0];
                if (UnwrapConvert(target) is StructuralTypeShaperExpression shaper && ReferenceEquals(shaper.StructuralType, entityType))
                {
                    if (TableStorageQueryableMethodTranslatingExpressionVisitor.TryRewriteEFProperty(node, entityType, entityParam, out Expression? rewritten))
                    {
                        return rewritten!;
                    }
                }
            }

            return base.VisitMethodCall(node);
        }
    }
}
