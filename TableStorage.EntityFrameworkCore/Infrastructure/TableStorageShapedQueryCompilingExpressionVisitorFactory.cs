using Microsoft.EntityFrameworkCore.Query;
using TableStorage.EntityFrameworkCore.Query.Internal;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageShapedQueryCompilingExpressionVisitorFactory(
    ShapedQueryCompilingExpressionVisitorDependencies dependencies)
    : IShapedQueryCompilingExpressionVisitorFactory
{
    public ShapedQueryCompilingExpressionVisitor Create(QueryCompilationContext queryCompilationContext)
    {
        ArgumentNullException.ThrowIfNull(queryCompilationContext);

        return new TableStorageShapedQueryCompilingExpressionVisitor(dependencies, queryCompilationContext);
    }
}
