using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using TableStorage.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore.Storage;
using TableStorage.Tests.Infrastructure;

namespace TableStorage.Tests.EntityFrameworkCore;

[TableSet]
public partial class ODataTestEntity
{
    public string? Name { get; set; }
    public int Qty { get; set; }
    public long Big { get; set; }
    public double Ratio { get; set; }
    public bool IsActive { get; set; }
    public Guid Id { get; set; }
    public DateTime Created { get; set; }
    public DateTimeOffset Updated { get; set; }
    public byte[]? Blob { get; set; }
}

public abstract class ODataTestAnimal
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? Kind { get; set; }
}

public abstract class ODataTestMammal : ODataTestAnimal
{
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public sealed partial class ODataTestCat : ODataTestMammal
{
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public sealed partial class ODataTestDog : ODataTestMammal
{
}

public sealed class ODataTestFilterDbContext(DbContextOptions<ODataTestFilterDbContext> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ODataTestEntity>().HasKey(entity => new { entity.PartitionKey, entity.RowKey });
        modelBuilder.Entity<ODataTestEntity>().ToTableStorage("ODataTestEntities");

        modelBuilder.Entity<ODataTestAnimal>().HasKey(animal => new { animal.PartitionKey, animal.RowKey });
        modelBuilder.Entity<ODataTestAnimal>()
            .HasDiscriminator(animal => animal.Kind)
            .HasValue<ODataTestMammal>("mammal")
            .HasValue<ODataTestCat>("cat")
            .HasValue<ODataTestDog>("dog");
        modelBuilder.Entity<ODataTestAnimal>().ToTableStorage("ODataTestAnimals");

    }
}

public sealed class TableEntityODataFilterTranslatorTests
{
    private static readonly IModel s_model = BuildModel();

    private static IModel BuildModel()
    {
        DbContextOptions<ODataTestFilterDbContext> options = new DbContextOptionsBuilder<ODataTestFilterDbContext>()
            .UseTableStorage(AzuriteFixture.DevelopmentStorageConnectionString)
            .Options;

        using ODataTestFilterDbContext context = new(options);
        return context.Model;
    }

    private static IReadOnlyEntityType Entity<T>() => s_model.FindEntityType(typeof(T))!;

    private static T Echo<T>(T value) => value;

    private static string Translate<T>(Expression<Func<T, bool>> filter)
        where T : class
        => TableEntityODataFilterTranslator.Translate(Entity<T>(), filter);

    [Fact]
    public void AndAlso_TranslatesToParenthesizedAnd()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Qty > 5 && x.Name == "a";

        Assert.Equal("(Qty gt 5 and Name eq 'a')", Translate(filter));
    }

    [Fact]
    public void OrElse_TranslatesToParenthesizedOr()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Qty == 1 || x.Qty == 2;

        Assert.Equal("(Qty eq 1 or Qty eq 2)", Translate(filter));
    }

    [Fact]
    public void NestedLogicalOperators_TranslateRecursively()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => (x.Qty == 1 || x.Qty == 2) && x.IsActive;

        Assert.Equal("((Qty eq 1 or Qty eq 2) and IsActive eq true)", Translate(filter));
    }

    [Fact]
    public void Not_BooleanProperty_TranslatesToFalseEquality()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => !x.IsActive;

        Assert.Equal("IsActive eq false", Translate(filter));
    }

    [Fact]
    public void Not_NegatedCompoundExpression_TranslatesToNotGroup()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => !(x.Qty > 1 && x.Qty < 9);

        Assert.Equal("not ((Qty gt 1 and Qty lt 9))", Translate(filter));
    }

    [Fact]
    public void BareBooleanProperty_TranslatesToTrueEquality()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.IsActive;

        Assert.Equal("IsActive eq true", Translate(filter));
    }

    [Fact]
    public void FlippedComparison_ConstantOnLeft_SwapsOperator()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => 5 < x.Qty;

        Assert.Equal("Qty gt 5", Translate(filter));
    }

    [Fact]
    public void FlippedEquality_ConstantOnLeft_KeepsOperator()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => "a" == x.Name;

        Assert.Equal("Name eq 'a'", Translate(filter));
    }

    [Fact]
    public void StringCompare_TwoArguments_GreaterThanZero()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => string.Compare(x.Name, "m") > 0;

        Assert.Equal("Name gt 'm'", Translate(filter));
    }

    [Fact]
    public void StringCompare_OrdinalComparison_LessThanZero()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => string.Compare(x.Name, "m", StringComparison.Ordinal) < 0;

        Assert.Equal("Name lt 'm'", Translate(filter));
    }

    [Fact]
    public void StringCompare_ConstantFirst_FlipsOperator()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => string.Compare("m", x.Name) < 0;

        Assert.Equal("Name gt 'm'", Translate(filter));
    }

    [Fact]
    public void StringCompareTo_InstanceMethod_GreaterOrEqual()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Name!.CompareTo("m") >= 0;

        Assert.Equal("Name ge 'm'", Translate(filter));
    }

    [Fact]
    public void StringCompare_EqualsZero_TranslatesToEquality()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => string.Compare(x.Name, "m") == 0;

        Assert.Equal("Name eq 'm'", Translate(filter));
    }

    [Fact]
    public void StringCompare_UnsupportedComparison_Throws()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => string.Compare(x.Name, "m", StringComparison.OrdinalIgnoreCase) < 0;

        Assert.Throws<NotSupportedException>(() => Translate(filter));
    }

    [Fact]
    public void UnsupportedMemberOperation_Throws()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Name!.Length == 3;

        Assert.Throws<NotSupportedException>(() => Translate(filter));
    }

    [Fact]
    public void ConstantBooleanBody_TranslatesToLiteral()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => true;

        Assert.Equal("true", Translate(filter));
    }

    [Theory]
    [InlineData("O'Brien", "Name eq 'O''Brien'")]
    [InlineData("", "Name eq ''")]
    [InlineData(null, "Name eq null")]
    public void StringLiteral_EscapesSingleQuotes_AndHandlesNull(string? value, string expected)
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Name == value;

        Assert.Equal(expected, Translate(filter));
    }

    [Theory]
    [InlineData(true, "IsActive eq true")]
    [InlineData(false, "IsActive eq false")]
    public void BoolLiteral_TranslatesToTrueOrFalse(bool value, string expected)
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.IsActive == value;

        Assert.Equal(expected, Translate(filter));
    }

    [Fact]
    public void IntLiteral_TranslatesToPlainNumber()
    {
        int value = Echo(42);
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Qty == value;

        Assert.Equal("Qty eq 42", Translate(filter));
    }

    [Fact]
    public void LongLiteral_AppendsLongSuffix()
    {
        long value = Echo(5L);
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Big == value;

        Assert.Equal("Big eq 5L", Translate(filter));
    }

    [Theory]
    [InlineData(1.5, "Ratio eq 1.5")]
    [InlineData(2.0, "Ratio eq 2.0")]
    [InlineData(1e20, "Ratio eq 1E+20")]
    [InlineData(double.NaN, "Ratio eq NaN")]
    [InlineData(double.PositiveInfinity, "Ratio eq INF")]
    [InlineData(double.NegativeInfinity, "Ratio eq -INF")]
    public void DoubleLiteral_UsesRoundTripAndSpecialValues(double value, string expected)
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Ratio == value;

        Assert.Equal(expected, Translate(filter));
    }

    [Fact]
    public void GuidLiteral_UsesGuidPrefix()
    {
        Guid value = Guid.Parse("11111111-2222-3333-4444-555555555555");
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Id == value;

        Assert.Equal("Id eq guid'11111111-2222-3333-4444-555555555555'", Translate(filter));
    }

    [Fact]
    public void DateTime_UnspecifiedKind_TreatedAsUtc()
    {
        DateTime value = new(2024, 1, 2, 3, 4, 5, DateTimeKind.Unspecified);
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Created == value;

        Assert.Equal("Created eq datetime'2024-01-02T03:04:05.0000000Z'", Translate(filter));
    }

    [Fact]
    public void DateTimeOffset_ConvertedToUtc()
    {
        DateTimeOffset value = new(2024, 1, 2, 3, 4, 5, TimeSpan.FromHours(2));
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Updated == value;

        Assert.Equal("Updated eq datetime'2024-01-02T01:04:05.0000000Z'", Translate(filter));
    }

    [Fact]
    public void ByteArrayLiteral_UsesHexBinaryPrefix()
    {
        byte[] value = [0x0A, 0x0B, 0xFF];
        Expression<Func<ODataTestEntity, bool>> filter = x => x.Blob == value;

        Assert.Equal("Blob eq X'0A0BFF'", Translate(filter));
    }

    [Fact]
    public void CombineFilters_BothNonEmpty_WrapsEachSide()
    {
        Assert.Equal("(a eq 1) and (b eq 2)", TableEntityODataFilterTranslator.CombineFilters("a eq 1", "b eq 2"));
    }

    [Fact]
    public void CombineFilters_FirstEmpty_ReturnsSecond()
    {
        Assert.Equal("b eq 2", TableEntityODataFilterTranslator.CombineFilters(string.Empty, "b eq 2"));
    }

    [Fact]
    public void CombineFilters_SecondEmpty_ReturnsFirst()
    {
        Assert.Equal("a eq 1", TableEntityODataFilterTranslator.CombineFilters("a eq 1", null));
    }

    [Fact]
    public void CombineFilters_BothEmpty_ReturnsNull()
    {
        Assert.Null(TableEntityODataFilterTranslator.CombineFilters(string.Empty, null));
    }

    [Fact]
    public void BuildDiscriminatorFilter_RootType_ReturnsNullWithConcreteTypes()
    {
        string? filter = TableEntityODataFilterTranslator.BuildDiscriminatorFilter(Entity<ODataTestAnimal>(), out bool hasConcreteTypes);

        Assert.Null(filter);
        Assert.True(hasConcreteTypes);
    }

    [Fact]
    public void BuildDiscriminatorFilter_SingleConcreteLeaf_ReturnsEquality()
    {
        string? filter = TableEntityODataFilterTranslator.BuildDiscriminatorFilter(Entity<ODataTestCat>(), out bool hasConcreteTypes);

        Assert.Equal("Kind eq 'cat'", filter);
        Assert.True(hasConcreteTypes);
    }

    [Fact]
    public void BuildDiscriminatorFilter_MultiConcreteHierarchy_OrsAllConcreteTypes()
    {
        string? filter = TableEntityODataFilterTranslator.BuildDiscriminatorFilter(Entity<ODataTestMammal>(), out bool hasConcreteTypes);

        Assert.True(hasConcreteTypes);
        Assert.NotNull(filter);
        Assert.StartsWith("(", filter, StringComparison.Ordinal);
        Assert.EndsWith(")", filter, StringComparison.Ordinal);
        Assert.Equal(1, filter.Split(" or ", StringSplitOptions.None).Length - 1);
        Assert.Contains("Kind eq 'cat'", filter, StringComparison.Ordinal);
        Assert.Contains("Kind eq 'dog'", filter, StringComparison.Ordinal);
    }

    [Fact]
    public void TypeIs_TphHierarchy_TranslatesToDiscriminatorEquality()
    {
        Expression<Func<ODataTestAnimal, bool>> filter = x => x is ODataTestCat;

        Assert.Equal("Kind eq 'cat'", TableEntityODataFilterTranslator.Translate(Entity<ODataTestAnimal>(), filter));
    }

    [Fact]
    public void AsNotNull_TphHierarchy_TranslatesToDiscriminatorEquality()
    {
        Expression<Func<ODataTestAnimal, bool>> filter = x => (x as ODataTestCat) != null;

        Assert.Equal("Kind eq 'cat'", TableEntityODataFilterTranslator.Translate(Entity<ODataTestAnimal>(), filter));
    }

    [Fact]
    public void AsIsNull_TphHierarchy_NegatesDiscriminatorEquality()
    {
        Expression<Func<ODataTestAnimal, bool>> filter = x => (x as ODataTestCat) == null;

        Assert.Equal("not (Kind eq 'cat')", TableEntityODataFilterTranslator.Translate(Entity<ODataTestAnimal>(), filter));
    }

    [Fact]
    public void TypeIs_NonHierarchyAssignableType_TranslatesToTrue()
    {
        Expression<Func<ODataTestEntity, bool>> filter = x => x is ODataTestEntity;

        Assert.Equal("true", Translate(filter));
    }
}
