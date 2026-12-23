using System.Linq.Expressions;
using Azure;
using Azure.Data.Tables;
using TableStorage.Visitors;

namespace TableStorage.Tests.Linq;

public enum MergeStatus
{
    Pending,
    Active,
    Shipped,
}

public sealed class MergeTarget : ITableEntity
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public DateTimeOffset? Timestamp { get; set; }
    public ETag ETag { get; set; }
    public string? Owner { get; set; }
    public string? Ident { get; set; }
    public string? Name { get; set; }
    public int Qty { get; set; }
    public MergeStatus Status { get; set; }
    public MergeStatus? OptionalStatus { get; set; }
    public int? OptionalQty { get; set; }
}

public sealed class MergeVisitorTests
{
    private static readonly ModelInfo s_model = new(null, null, typeof(MergeTarget));
    private static readonly ModelInfo s_proxyModel = new("Owner", "Ident", typeof(MergeTarget));
    private static readonly Func<Type, ModelInfo> s_getModelInfo = type => new ModelInfo(null, null, type);
    private static readonly Func<Type, ModelInfo> s_getProxyModelInfo = type => new ModelInfo("Owner", "Ident", type);
    private static readonly MergeVisitorAndValidator s_validator = new();

    private static T Echo<T>(T value) => value;

    private static TableEntity Merge(Expression<Func<MergeTarget>> expression, ModelInfo? modelInfo = null)
        => s_validator.VisitForMergeAndValidate(modelInfo ?? s_model, s_getModelInfo, expression);

    [Fact]
    public void ValidMerge_StoresKeysAndConstantValues()
    {
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", Name = "n", Qty = 3 });

        Assert.Equal("p", entity.PartitionKey);
        Assert.Equal("r", entity.RowKey);
        Assert.Equal("n", entity["Name"]);
        Assert.Equal(3, entity["Qty"]);
    }

    [Fact]
    public void ProxyKeys_MapOwnerAndIdentToPartitionAndRowKey()
    {
        TableEntity entity = Merge(() => new MergeTarget { Owner = "p", Ident = "r", Name = "n" }, s_proxyModel);

        Assert.Equal("p", entity.PartitionKey);
        Assert.Equal("r", entity.RowKey);
        Assert.Equal("n", entity["Name"]);
    }

    [Fact]
    public void CapturedVariable_IsEvaluatedIntoEntity()
    {
        string captured = Echo("c");
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", Name = captured });

        Assert.Equal("c", entity["Name"]);
    }

    [Fact]
    public void EnumProperty_IsStoredAsUnderlyingInt()
    {
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", Status = MergeStatus.Active });

        Assert.Equal((int)MergeStatus.Active, entity["Status"]);
    }

    [Fact]
    public void NullableEnumProperty_IsStoredAsUnderlyingInt()
    {
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", OptionalStatus = MergeStatus.Shipped });

        Assert.Equal((int)MergeStatus.Shipped, entity["OptionalStatus"]);
    }

    [Fact]
    public void NullableIntProperty_WithValue_IsStored()
    {
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", OptionalQty = 7 });

        Assert.Equal(7, entity["OptionalQty"]);
    }

    [Fact]
    public void NullableIntProperty_WithNull_IsStoredAsNull()
    {
        TableEntity entity = Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", OptionalQty = null });

        Assert.True(entity.ContainsKey("OptionalQty"));
        Assert.Null(entity["OptionalQty"]);
    }

    [Fact]
    public void EmptyInitializer_ThrowsNotSupported()
    {
        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => Merge(() => new MergeTarget()));

        Assert.Equal("Merge expression is not supported", exception.Message);
    }

    [Fact]
    public void ComplexExpression_ThrowsNotSupported()
    {
        int offset = Echo(1);

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => Merge(() => new MergeTarget { PartitionKey = "p", RowKey = "r", Qty = offset + 1 }));

        Assert.Equal("Merge expression is not supported", exception.Message);
    }

    [Fact]
    public void MissingPartitionKey_ThrowsNotSupported()
    {
        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => Merge(() => new MergeTarget { RowKey = "r", Name = "n" }));

        Assert.Equal("PartitionKey is a required field to be able to merge", exception.Message);
    }

    [Fact]
    public void MissingRowKey_ThrowsNotSupported()
    {
        NotSupportedException exception = Assert.Throws<NotSupportedException>(() => Merge(() => new MergeTarget { PartitionKey = "p", Name = "n" }));

        Assert.Equal("RowKey is a required field to be able to merge", exception.Message);
    }

    [Fact]
    public void MergeVisitor_WithoutModelInfo_ResolvesProxiesFromConstructedType()
    {
        MergeVisitor visitor = new(null, s_getProxyModelInfo);
        Expression<Func<MergeTarget>> expression = () => new MergeTarget { Owner = "p", Ident = "r", Name = "n" };

        visitor.Visit(expression);

        Assert.Equal(typeof(MergeTarget), visitor.ConstructedType);
        Assert.Contains("PartitionKey", visitor.Members);
        Assert.Contains("RowKey", visitor.Members);
        Assert.Contains("Name", visitor.Members);
        Assert.Equal("p", visitor.Entity.PartitionKey);
        Assert.Equal("r", visitor.Entity.RowKey);
        Assert.False(visitor.IsComplex);
        Assert.True(visitor.HasMerges);
    }

    [Fact]
    public void MergeVisitor_ComplexMember_IsReported()
    {
        int offset = Echo(1);
        MergeVisitor visitor = new(s_model, s_getModelInfo);
        Expression<Func<MergeTarget>> expression = () => new MergeTarget { PartitionKey = "p", RowKey = "r", Qty = offset + 1 };

        visitor.Visit(expression);

        Assert.True(visitor.IsComplex);
        Assert.Contains("Qty", visitor.ComplexMembers);
    }

    [Fact]
    public void MergeVisitor_EmptyInitializer_HasNoMerges()
    {
        MergeVisitor visitor = new(s_model, s_getModelInfo);
        Expression<Func<MergeTarget>> expression = () => new MergeTarget();

        visitor.Visit(expression);

        Assert.False(visitor.HasMerges);
        Assert.Empty(visitor.Entity);
    }
}
