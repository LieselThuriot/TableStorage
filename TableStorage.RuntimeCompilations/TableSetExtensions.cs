using System.Linq.Expressions;
using TableStorage.Linq;
using TableStorage.Visitors;

namespace TableStorage;

public static class TableSetExtensions
{
    extension<T>(TableSet<T> table) where T : class, ITableEntity
    {
        public Task<int> BatchUpdateAsync(Expression<Func<T, T>> update, CancellationToken token = default)
        {
            CompilingTableSetQueryHelper<T> helper = new(table);
            return helper.BatchUpdateAsync(update, token);
        }

        public Task<int> BatchUpdateTransactionAsync(Expression<Func<T, T>> update, CancellationToken token = default)
        {
            CompilingTableSetQueryHelper<T> helper = new(table);
            return helper.BatchUpdateTransactionAsync(update, token);
        }

        public ITableEnumerable<TResult> Select<TResult>(Expression<Func<T, TResult>> selector)
        {
            CompilingTableSetQueryHelper<T> helper = new(table);
            return helper.SetFieldsAndTransform(selector);
        }

        public Task UpdateAsync(Expression<Func<T>> exp, CancellationToken cancellationToken = default)
        {
            TableEntity entity = Visitor.VisitForMergeAndValidate(table.ModelInfo, table.GetModelInfo, exp);
            table.StampPolymorphicDiscriminator(entity, ResolveExpressionEntityType(exp.Body), isUpsert: false);

            if (entity.ETag == default)
            {
                entity.ETag = ETag.All;
            }

            return table.UpdateAsync(entity, cancellationToken);
        }

        public Task UpsertAsync(Expression<Func<T>> exp, CancellationToken cancellationToken = default)
        {
            TableEntity entity = Visitor.VisitForMergeAndValidate(table.ModelInfo, table.GetModelInfo, exp);
            table.StampPolymorphicDiscriminator(entity, ResolveExpressionEntityType(exp.Body), isUpsert: true);
            return table.UpsertAsync(entity, cancellationToken);
        }
    }

    private static Type ResolveExpressionEntityType(Expression body)
    {
        while (body is UnaryExpression { NodeType: ExpressionType.Convert or ExpressionType.ConvertChecked } unary)
        {
            body = unary.Operand;
        }

        return body.Type;
    }

    internal static IMergeVisitorAndValidator Visitor
    {
        get;
        set => field = value ?? throw new ArgumentNullException(nameof(value));
    } = new MergeVisitorAndValidator();
}

internal interface IMergeVisitorAndValidator
{
    public TableEntity VisitForMergeAndValidate<T>(ModelInfo modelInfo, Func<Type, ModelInfo> getModelInfo, Expression<Func<T>> exp)
        where T : class, ITableEntity;
}