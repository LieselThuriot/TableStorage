using Microsoft.EntityFrameworkCore.Query;
using TableStorage.EntityFrameworkCore.Query.Internal;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageQueryableMethodTranslatingExpressionVisitorFactory(
    QueryableMethodTranslatingExpressionVisitorDependencies dependencies)
    : IQueryableMethodTranslatingExpressionVisitorFactory
{
    public QueryableMethodTranslatingExpressionVisitor Create(QueryCompilationContext queryCompilationContext)
    {
        ArgumentNullException.ThrowIfNull(queryCompilationContext);

        return new TableStorageQueryableMethodTranslatingExpressionVisitor(dependencies, queryCompilationContext);
    }
}
