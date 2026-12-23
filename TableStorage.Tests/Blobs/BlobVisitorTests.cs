using System.Linq.Expressions;
using TableStorage.Visitors;

namespace TableStorage.Tests.Blobs;

public sealed class BlobQueryItem
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? Owner { get; set; }
    public string? Ident { get; set; }
    public string? Category { get; set; }
    public int Priority { get; set; }
    public BlobStatus Status { get; set; }
    public BlobStatus? OptionalStatus { get; set; }
    public string? Notes { get; set; }
}

public enum BlobStatus
{
    Draft,
    Active,
}

public enum BlobPriorityLevel
{
    Low,
    High,
}

public sealed class BlobTagItem : IBlobEntity
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? Owner { get; set; }
    public string? Ident { get; set; }
    public string? Category { get; set; }
    public int Priority { get; set; }
    public BlobStatus Status { get; set; }
    public BlobStatus? OptionalStatus { get; set; }
    public string? Other { get; set; }

    public object this[string key] => key switch
    {
        "Category" => Category ?? string.Empty,
        _ => string.Empty,
    };
}

public sealed class BlobVisitorTests
{
    private static readonly ModelInfo s_defaultModel = new(null, null, typeof(BlobQueryItem));

    private static BlobQueryVisitor VisitQuery(Expression<Func<BlobQueryItem, bool>> expression, ModelInfo? modelInfo = null, params string[] tags)
    {
        BlobQueryVisitor visitor = new(modelInfo ?? s_defaultModel, tags);
        visitor.Visit(expression.Body);
        return visitor;
    }

    [Fact]
    public void PartitionAndRowKeys_AndAlso_BuildsTagFilter()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.PartitionKey == "p" && x.RowKey == "r");

        Assert.Equal("partition = 'p' and row = 'r'", visitor.Filter);
        Assert.True(visitor.SimpleFilter);
        Assert.False(visitor.Error);
        Assert.False(visitor.OperandError);
        Assert.True(visitor.TagOnlyFilter);
    }

    [Fact]
    public void CustomTagProperty_Equality_QuotesTagKey()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category == "book", null, "Category");

        Assert.Equal("\"Category\" = 'book'", visitor.Filter);
        Assert.True(visitor.SimpleFilter);
        Assert.False(visitor.Error);
    }

    [Fact]
    public void TagValue_SingleQuotes_AreEscaped()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category == "O'Neil", null, "Category");

        Assert.Equal("\"Category\" = 'O''Neil'", visitor.Filter);
    }

    [Fact]
    public void ReversedOperands_EqualityWithConstantFirst_StillBuildsFilter()
    {
        BlobQueryVisitor visitor = VisitQuery(x => "a" == x.Category, null, "Category");

        Assert.Equal("\"Category\" = 'a'", visitor.Filter);
        Assert.False(visitor.Error);
    }

    [Fact]
    public void OrElse_SetsOperandError()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category == "a" || x.Category == "b", null, "Category");

        Assert.Equal("\"Category\" = 'a' or \"Category\" = 'b'", visitor.Filter);
        Assert.True(visitor.OperandError);
        Assert.True(visitor.Error);
    }

    [Fact]
    public void NotEqual_SetsOperandError()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category != "a", null, "Category");

        Assert.Equal("\"Category\" != 'a'", visitor.Filter);
        Assert.True(visitor.OperandError);
        Assert.True(visitor.Error);
    }

    [Fact]
    public void UnaryNot_SetsErrorAndClearsSimpleAndTagOnlyFlags()
    {
        BlobQueryVisitor visitor = VisitQuery(x => !(x.Category == "a"), null, "Category");

        Assert.Equal("\"Category\" = 'a'", visitor.Filter);
        Assert.True(visitor.Error);
        Assert.False(visitor.OperandError);
        Assert.False(visitor.SimpleFilter);
        Assert.False(visitor.TagOnlyFilter);
    }

    [Fact]
    public void NonTagProperty_ClearsSimpleAndTagOnlyFlags()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Priority > 3, null, "Category");

        Assert.Null(visitor.Filter);
        Assert.False(visitor.SimpleFilter);
        Assert.False(visitor.TagOnlyFilter);
    }

    [Fact]
    public void DuplicateTagKeys_MarksFilterNotUnique()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category == "a" && x.Category == "b", null, "Category");

        Assert.Equal("\"Category\" = 'a' and \"Category\" = 'b'", visitor.Filter);
        Assert.False(visitor.Tags.IsUnique());
        Assert.False(visitor.SimpleFilter);
    }

    [Fact]
    public void UniqueTagKeys_KeepSimpleFilter()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Category == "a" && x.RowKey == "r", null, "Category");

        Assert.True(visitor.Tags.IsUnique());
        Assert.True(visitor.SimpleFilter);
    }

    [Fact]
    public void IntegerTagLiteral_ConvertsToStringValue()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Priority == 5, null, "Priority");

        Assert.Equal("\"Priority\" = '5'", visitor.Filter);
        Assert.False(visitor.Error);
    }

    [Fact]
    public void EnumTagLiteral_ConvertsToNameValue()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.Status == BlobStatus.Active, null, "Status");

        Assert.Equal("\"Status\" = 'Active'", visitor.Filter);
        Assert.False(visitor.Error);
    }

    [Fact]
    public void ReversedOperands_Inequalities_FlipOperator()
    {
        BlobQueryVisitor lessThan = VisitQuery(x => 5 < x.Priority, null, "Priority");
        Assert.Equal("\"Priority\" > '5'", lessThan.Filter);
        Assert.False(lessThan.Error);

        BlobQueryVisitor greaterOrEqual = VisitQuery(x => 10 >= x.Priority, null, "Priority");
        Assert.Equal("\"Priority\" <= '10'", greaterOrEqual.Filter);
        Assert.False(greaterOrEqual.Error);

        BlobQueryVisitor greaterThan = VisitQuery(x => 5 > x.Priority, null, "Priority");
        Assert.Equal("\"Priority\" < '5'", greaterThan.Filter);
        Assert.False(greaterThan.Error);

        BlobQueryVisitor lessOrEqual = VisitQuery(x => 10 <= x.Priority, null, "Priority");
        Assert.Equal("\"Priority\" >= '10'", lessOrEqual.Filter);
        Assert.False(lessOrEqual.Error);

        BlobQueryVisitor equality = VisitQuery(x => 5 == x.Priority, null, "Priority");
        Assert.Equal("\"Priority\" = '5'", equality.Filter);
        Assert.False(equality.Error);

        BlobQueryVisitor reversedEnum = VisitQuery(x => BlobStatus.Active == x.Status, null, "Status");
        Assert.Equal("\"Status\" = 'Active'", reversedEnum.Filter);
        Assert.False(reversedEnum.Error);
    }

    [Fact]
    public void NullableEnumTag_ComparesValueAndHandlesNull()
    {
        BlobQueryVisitor active = VisitQuery(x => x.OptionalStatus == BlobStatus.Active, null, "OptionalStatus");
        Assert.Equal("\"OptionalStatus\" = 'Active'", active.Filter);
        Assert.False(active.Error);

        BlobQueryVisitor nullComparison = VisitQuery(x => x.OptionalStatus == null, null, "OptionalStatus");
        Assert.Null(nullComparison.Filter);
        Assert.False(nullComparison.Error);
        Assert.False(nullComparison.SimpleFilter);
    }

    [Fact]
    public void ProxyKeys_MapToPartitionAndRow()
    {
        ModelInfo modelInfo = new("Owner", "Ident", typeof(BlobQueryItem));
        BlobQueryVisitor visitor = new(modelInfo, []);

        Expression<Func<BlobQueryItem, bool>> expression = x => x.Owner == "p" && x.Ident == "r";
        visitor.Visit(expression.Body);

        Assert.Equal("partition = 'p' and row = 'r'", visitor.Filter);
    }

    [Fact]
    public void NonConstantTagValue_SetsError()
    {
        Expression<Func<BlobQueryItem, bool>> expression = x => x.Category == x.Notes;

        BlobQueryVisitor visitor = new(s_defaultModel, ["Category"]);
        visitor.Visit(expression.Body);

        Assert.True(visitor.Error);
    }

    [Fact]
    public void InvokedLambda_VisitsLambdaBody()
    {
        Expression<Func<BlobQueryItem, bool>> inner = x => x.Category == "a";
        ParameterExpression parameter = Expression.Parameter(typeof(BlobQueryItem), "x");
        InvocationExpression invocation = Expression.Invoke(inner, parameter);

        BlobQueryVisitor visitor = new(s_defaultModel, ["Category"]);
        visitor.Visit(invocation);

        Assert.Equal("\"Category\" = 'a'", visitor.Filter);
    }

    [Fact]
    public void TagCollection_HasOthersThanDefaultKeys_ReflectsCustomKeys()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.PartitionKey == "p" && x.Category == "a", null, "Category");

        Assert.True(visitor.Tags.HasOthersThanDefaultKeys());
        Assert.Equal(2, visitor.Tags.ToLookup().Count);
    }

    [Fact]
    public void TagCollection_OnlyDefaultKeys_HasNoOtherKeys()
    {
        BlobQueryVisitor visitor = VisitQuery(x => x.PartitionKey == "p" && x.RowKey == "r");

        Assert.False(visitor.Tags.HasOthersThanDefaultKeys());
    }

    [Fact]
    public void TagQueryVisitor_EqualityOnTag_EvaluatesAgainstAccessor()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Category == "book";
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Category"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Category"] = "book" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Category"] = "movie" })));
    }

    [Fact]
    public void TagQueryVisitor_PartitionAndRowKeys_MapToProxyTags()
    {
        ModelInfo modelInfo = new("Owner", "Ident", typeof(BlobTagItem));
        Expression<Func<BlobTagItem, bool>> expression = x => x.Owner == "p" && x.Ident == "r";
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, modelInfo, []);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["partition"] = "p", ["row"] = "r" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["partition"] = "p", ["row"] = "other" })));
    }

    [Fact]
    public void TagQueryVisitor_IntegerTagLiteral_ComparesAsString()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Priority == 5;
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Priority"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Priority"] = "5" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Priority"] = "6" })));
    }

    [Fact]
    public void TagQueryVisitor_EnumTagLiteral_ComparesAsName()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Status == BlobStatus.Active;
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Status"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Active" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Draft" })));
    }

    [Fact]
    public void TagQueryVisitor_ReversedEnumTagLiteral_ComparesAsName()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => BlobStatus.Active == x.Status;
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Status"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Active" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Draft" })));
    }

    [Fact]
    public void TagQueryVisitor_NullableEnumTag_ComparesValueAndNull()
    {
        Expression<Func<BlobTagItem, bool>> activeExpr = x => x.OptionalStatus == BlobStatus.Active;
        Func<BlobTagAccessor, bool> activeCompiled = CompileTagFilter(activeExpr, ["OptionalStatus"]);

        Assert.True(activeCompiled(new BlobTagAccessor(new Dictionary<string, string> { ["OptionalStatus"] = "Active" })));
        Assert.False(activeCompiled(new BlobTagAccessor(new Dictionary<string, string> { ["OptionalStatus"] = "Draft" })));
        Assert.False(activeCompiled(new BlobTagAccessor(new Dictionary<string, string>())));

        Expression<Func<BlobTagItem, bool>> nullExpr = x => x.OptionalStatus == null;
        Func<BlobTagAccessor, bool> nullCompiled = CompileTagFilter(nullExpr, ["OptionalStatus"]);

        Assert.True(nullCompiled(new BlobTagAccessor(new Dictionary<string, string>())));
        Assert.False(nullCompiled(new BlobTagAccessor(new Dictionary<string, string> { ["OptionalStatus"] = "Active" })));
    }

    [Fact]
    public void TagQueryVisitor_NonTagEnumMember_BecomesConstantTrue()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Status == BlobStatus.Active;
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Category"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string>())));
    }

    [Fact]
    public void TagQueryVisitor_LogicalAnd_CombinesTagClauses()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Category == "a" && x.Priority == 5;
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Category", "Priority"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Category"] = "a", ["Priority"] = "5" })));
        Assert.False(compiled(new BlobTagAccessor(new Dictionary<string, string> { ["Category"] = "a", ["Priority"] = "4" })));
    }

    [Fact]
    public void EnumTagRangeComparisons_SetErrorAndDoNotEmitTagFilter()
    {
        BlobQueryVisitor forward = VisitQuery(x => x.Status > BlobStatus.Draft, null, "Status");
        Assert.True(forward.Error);
        Assert.False(forward.SimpleFilter);
        Assert.False(forward.TagOnlyFilter);
        Assert.Null(forward.Filter);

        BlobQueryVisitor reversed = VisitQuery(x => BlobStatus.Draft < x.Status, null, "Status");
        Assert.True(reversed.Error);
        Assert.False(reversed.SimpleFilter);
        Assert.False(reversed.TagOnlyFilter);
        Assert.Null(reversed.Filter);
    }

    [Theory]
    [InlineData(BlobPriorityLevel.High, 3.7)]
    public void CapturedCastToInt_DoesNotStripValueChangingConvert(BlobPriorityLevel level, double d)
    {
        BlobQueryVisitor enumCast = VisitQuery(x => x.Priority == (int)level, null, "Priority");
        Assert.True(enumCast.Error);
        Assert.False(enumCast.SimpleFilter);
        Assert.DoesNotContain("'High'", enumCast.Filter ?? string.Empty, StringComparison.Ordinal);

        BlobQueryVisitor doubleCast = VisitQuery(x => x.Priority == (int)d, null, "Priority");
        Assert.True(doubleCast.Error);
        Assert.False(doubleCast.SimpleFilter);
        Assert.DoesNotContain("'3.7'", doubleCast.Filter ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void TagQueryVisitor_EnumRangeComparisons_DeferToEntityFilter()
    {
        Func<BlobTagAccessor, bool> forward = CompileTagFilter(x => x.Status > BlobStatus.Draft, ["Status"]);
        Assert.True(forward(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Active" })));
        Assert.True(forward(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Draft" })));

        Func<BlobTagAccessor, bool> reversed = CompileTagFilter(x => BlobStatus.Draft < x.Status, ["Status"]);
        Assert.True(reversed(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Active" })));
        Assert.True(reversed(new BlobTagAccessor(new Dictionary<string, string> { ["Status"] = "Draft" })));
    }

    [Fact]
    public void TagQueryVisitor_NonTagMember_BecomesConstantTrue()
    {
        Expression<Func<BlobTagItem, bool>> expression = x => x.Other == "anything";
        Func<BlobTagAccessor, bool> compiled = CompileTagFilter(expression, ["Category"]);

        Assert.True(compiled(new BlobTagAccessor(new Dictionary<string, string>())));
    }

    private static Func<BlobTagAccessor, bool> CompileTagFilter(Expression<Func<BlobTagItem, bool>> expression, IReadOnlyCollection<string> tags)
        => CompileTagFilter(expression, new ModelInfo(null, null, typeof(BlobTagItem)), tags);

    private static Func<BlobTagAccessor, bool> CompileTagFilter(Expression<Func<BlobTagItem, bool>> expression, ModelInfo modelInfo, IReadOnlyCollection<string> tags)
    {
        BlobTagQueryVisitor<BlobTagItem> visitor = new(modelInfo, tags);
        LambdaExpression visited = (LambdaExpression)visitor.Visit(expression);
        return (Func<BlobTagAccessor, bool>)visited.Compile();
    }
}
