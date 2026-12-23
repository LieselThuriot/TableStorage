using System.Collections;
using System.Linq.Expressions;
using System.Text.Json;
using Azure;
using Azure.Data.Tables;
using TableStorage.Blobs;
using TableStorage.Linq;
using TableStorage.Tests.Contexts;
using TableStorage.Tests.Models;

namespace TableStorage.Tests.Core;

public sealed class ExtensionsChunkTests
{
    private sealed class ReadOnlyOnlyCollection<T>(IEnumerable<T> items, int count) : IReadOnlyCollection<T>
    {
        private readonly IEnumerable<T> _items = items;

        public int Count { get; } = count;

        public IEnumerator<T> GetEnumerator() => _items.GetEnumerator();

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static int[][] Materialize(IEnumerable<IEnumerable<int>> chunks)
        => [.. chunks.Select(chunk => chunk.ToArray())];

    [Fact]
    public void Array_Empty_ProducesNoChunks()
    {
        int[] source = [];

        Assert.Empty(Extensions.Chunk(source, 3));
    }

    [Fact]
    public void Collection_Empty_ProducesNoChunks()
    {
        List<int> source = [];

        Assert.Empty(Extensions.Chunk(source, 3));
    }

    [Fact]
    public void ReadOnlyCollection_Empty_ProducesNoChunks()
    {
        ReadOnlyOnlyCollection<int> source = new([], 0);

        Assert.Empty(Extensions.Chunk(source, 3));
    }

    [Fact]
    public void Array_ExactMultiple_ProducesFullChunks()
    {
        int[] source = [1, 2, 3, 4, 5, 6];

        Assert.Equal<int[][]>([[1, 2, 3], [4, 5, 6]], Materialize(Extensions.Chunk(source, 3)));
    }

    [Fact]
    public void Array_WithRemainder_ProducesTrailingPartialChunk()
    {
        int[] source = [1, 2, 3, 4, 5, 6, 7];

        Assert.Equal<int[][]>([[1, 2, 3], [4, 5, 6], [7]], Materialize(Extensions.Chunk(source, 3)));
    }

    [Fact]
    public void Array_ChunkSizeOne_ProducesSingleElementChunks()
    {
        int[] source = [1, 2, 3];

        Assert.Equal<int[][]>([[1], [2], [3]], Materialize(Extensions.Chunk(source, 1)));
    }

    [Fact]
    public void Collection_CountWithinSize_ReturnsSingleChunk()
    {
        List<int> source = [1, 2];

        Assert.Equal<int[][]>([[1, 2]], Materialize(Extensions.Chunk(source, 5)));
    }

    [Fact]
    public void Collection_CountExceedsSize_ChunksLazily()
    {
        List<int> source = [1, 2, 3, 4, 5];

        Assert.Equal<int[][]>([[1, 2], [3, 4], [5]], Materialize(Extensions.Chunk(source, 2)));
    }

    [Fact]
    public void ReadOnlyCollection_CountWithinSize_ReturnsSingleChunk()
    {
        ReadOnlyOnlyCollection<int> source = new([1, 2, 3], 3);

        Assert.Equal<int[][]>([[1, 2, 3]], Materialize(Extensions.Chunk(source, 3)));
    }

    [Fact]
    public void ReadOnlyCollection_CountExceedsSize_ChunksLazily()
    {
        ReadOnlyOnlyCollection<int> source = new([1, 2, 3, 4], 4);

        Assert.Equal<int[][]>([[1, 2, 3], [4]], Materialize(Extensions.Chunk(source, 3)));
    }

    [Fact]
    public void LazyEnumerable_Remainder_ProducesTrailingChunk()
    {
        IEnumerable<int> source = Enumerable.Range(1, 5).Where(x => x > 0);

        Assert.Equal<int[][]>([[1, 2], [3, 4], [5]], Materialize(Extensions.Chunk(source, 2)));
    }

    [Fact]
    public void LazyEnumerable_ExactMultiple_ProducesFullChunks()
    {
        IEnumerable<int> source = Enumerable.Range(1, 4).Where(x => x > 0);

        Assert.Equal<int[][]>([[1, 2], [3, 4]], Materialize(Extensions.Chunk(source, 2)));
    }

    [Fact]
    public void LazyEnumerable_ChunkSizeOne_ProducesSingleElementChunks()
    {
        IEnumerable<int> source = Enumerable.Range(1, 3).Where(x => x > 0);

        Assert.Equal<int[][]>([[1], [2], [3]], Materialize(Extensions.Chunk(source, 1)));
    }

    [Fact]
    public void LazyEnumerable_Empty_ProducesNoChunks()
    {
        IEnumerable<int> source = NoItems();

        Assert.Empty(Extensions.Chunk(source, 2));
    }

    [Fact]
    public void LazyEnumerable_EmptyArrayFromWhere_ProducesNoChunks()
    {
        IEnumerable<int> source = Enumerable.Empty<int>().Where(x => x > 0);

        Assert.Empty(Extensions.Chunk(source, 2));
    }

    private static IEnumerable<int> NoItems()
    {
        yield break;
    }
}

public sealed class TableOptionsTests
{
    [Fact]
    public void TransactionChunkSize_DefaultsTo100()
    {
        TableOptions options = new();

        Assert.Equal(100, options.TransactionChunkSize);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void TransactionChunkSize_NonPositive_ThrowsArgumentOutOfRange(int value)
    {
        TableOptions options = new();

        ArgumentOutOfRangeException exception = Assert.Throws<ArgumentOutOfRangeException>(() =>
        {
            options.TransactionChunkSize = value;
        });

        Assert.Equal("value", exception.ParamName);
        Assert.Equal(100, options.TransactionChunkSize);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public void TransactionChunkSize_Positive_IsAccepted(int value)
    {
        TableOptions options = new()
        {
            TransactionChunkSize = value,
        };

        Assert.Equal(value, options.TransactionChunkSize);
    }
}

public sealed class ITakenTableQueryableExtensionsTests
{
    private sealed class UnsupportedTakenTable : ITakenTableQueryable<UnsupportedEntity>
    {
        public IAsyncEnumerator<UnsupportedEntity> GetAsyncEnumerator(CancellationToken cancellationToken = default)
            => throw new NotImplementedException();

        public Task<int> BatchDeleteAsync(CancellationToken token = default) => throw new NotImplementedException();

        public Task<int> BatchDeleteTransactionAsync(CancellationToken token = default) => throw new NotImplementedException();

        public ISelectedTakenTableQueryable<UnsupportedEntity> SelectFields<TResult>(Expression<Func<UnsupportedEntity, TResult>> selector)
            => throw new NotImplementedException();

        public ITakenTableQueryable<UnsupportedEntity> Where(Expression<Func<UnsupportedEntity, bool>> predicate)
            => throw new NotImplementedException();

        public ITakenTableQueryable<UnsupportedEntity> ExistsIn<TElement>(Expression<Func<UnsupportedEntity, TElement>> predicate, IEnumerable<TElement> elements)
            => throw new NotImplementedException();

        public ITakenTableQueryable<UnsupportedEntity> NotExistsIn<TElement>(Expression<Func<UnsupportedEntity, TElement>> predicate, IEnumerable<TElement> elements)
            => throw new NotImplementedException();
    }

    public sealed class UnsupportedEntity : ITableEntity
    {
        public string PartitionKey { get; set; } = string.Empty;
        public string RowKey { get; set; } = string.Empty;
        public DateTimeOffset? Timestamp { get; set; }
        public ETag ETag { get; set; }
    }

    [Fact]
    public void Select_UnsupportedTableType_ThrowsNotSupportedWithSelectMessage()
    {
        UnsupportedTakenTable table = new();

        NotSupportedException exception = Assert.Throws<NotSupportedException>(() =>
            ITakenTableQueryableExtensions.Select(table, x => x.RowKey));

        Assert.Contains("Select", exception.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("BatchUpdateTransactionAsync", exception.Message, StringComparison.Ordinal);
    }
}

public sealed class UnregisteredBlobEntity : IBlobEntity
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;

    public object this[string key] => string.Empty;
}

public sealed class AotJsonBlobSerializerTests
{
    [Fact]
    public void SerializeThenDeserialize_RoundTripsEntity()
    {
        AotJsonBlobSerializer serializer = new(ModelSerializationContext.Default);
        Model5 model = new()
        {
            Id = "id-1",
            ContinuationToken = "token-1",
            Entries = [new Model5Entry { Creation = new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), Duration = 42 }],
        };

        BinaryData data = serializer.Serialize("table", model);
        Model5? roundTripped = serializer.Deserialize<Model5>("table", data);

        Assert.NotNull(roundTripped);
        Assert.Equal("id-1", roundTripped.Id);
        Assert.Equal("token-1", roundTripped.ContinuationToken);
        Assert.Single(roundTripped.Entries);
        Assert.Equal(42L, roundTripped.Entries[0].Duration);
        Assert.Equal(new DateTimeOffset(2024, 1, 2, 3, 4, 5, TimeSpan.Zero), roundTripped.Entries[0].Creation);
    }

    [Fact]
    public async Task DeserializeAsync_FromStream_RoundTripsEntity()
    {
        AotJsonBlobSerializer serializer = new(ModelSerializationContext.Default);
        Model5 model = new()
        {
            Id = "id-2",
            ContinuationToken = "token-2",
            Entries = [],
        };

        BinaryData data = serializer.Serialize("table", model);
        await using Stream stream = data.ToStream();

        Model5? roundTripped = await serializer.DeserializeAsync<Model5>("table", stream, TestContext.Current.CancellationToken);

        Assert.NotNull(roundTripped);
        Assert.Equal("id-2", roundTripped.Id);
        Assert.Equal("token-2", roundTripped.ContinuationToken);
    }

    [Fact]
    public void Serialize_TypeNotInContext_ThrowsInvalidOperation()
    {
        AotJsonBlobSerializer serializer = new(ModelSerializationContext.Default);

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(() =>
        {
            _ = serializer.Serialize("table", new UnregisteredBlobEntity());
        });

        Assert.Contains(nameof(UnregisteredBlobEntity), exception.Message, StringComparison.Ordinal);
    }
}

public sealed class LinqHelpersTests
{
    private static async IAsyncEnumerable<T> ToAsync<T>(params T[] items)
    {
        foreach (T item in items)
        {
            await Task.Yield();
            yield return item;
        }
    }

    [Fact]
    public async Task SingleAsync_OneItem_ReturnsItem()
    {
        int result = await TableStorage.Linq.Helpers.SingleAsync(ToAsync(42), TestContext.Current.CancellationToken);

        Assert.Equal(42, result);
    }

    [Fact]
    public Task SingleAsync_NoItems_Throws()
        => Assert.ThrowsAsync<InvalidOperationException>(() =>
            TableStorage.Linq.Helpers.SingleAsync(ToAsync(Array.Empty<string>()), TestContext.Current.CancellationToken));

    [Fact]
    public Task SingleAsync_ValueTypeNoItems_Throws()
        => Assert.ThrowsAsync<InvalidOperationException>(() =>
            TableStorage.Linq.Helpers.SingleAsync(ToAsync(Array.Empty<int>()), TestContext.Current.CancellationToken));

    [Fact]
    public async Task SingleAsync_ValueTypeZeroItem_ReturnsZero()
    {
        int result = await TableStorage.Linq.Helpers.SingleAsync(ToAsync(0), TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
    }

    [Fact]
    public async Task SingleAsync_MoreThanOneItem_Throws()
    {
        InvalidOperationException exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            TableStorage.Linq.Helpers.SingleAsync(ToAsync(1, 2), TestContext.Current.CancellationToken));

        Assert.Contains("more than one element", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FirstAsync_ReturnsFirstItem()
    {
        string result = await TableStorage.Linq.Helpers.FirstAsync(ToAsync("a", "b"), TestContext.Current.CancellationToken);

        Assert.Equal("a", result);
    }

    [Fact]
    public Task FirstAsync_EmptySequence_Throws()
        => Assert.ThrowsAsync<InvalidOperationException>(() =>
            TableStorage.Linq.Helpers.FirstAsync(ToAsync(Array.Empty<string>()), TestContext.Current.CancellationToken));

    [Fact]
    public Task FirstAsync_ValueTypeEmptySequence_Throws()
        => Assert.ThrowsAsync<InvalidOperationException>(() =>
            TableStorage.Linq.Helpers.FirstAsync(ToAsync(Array.Empty<int>()), TestContext.Current.CancellationToken));

    [Fact]
    public async Task FirstAsync_ValueTypeZeroItem_ReturnsZero()
    {
        int result = await TableStorage.Linq.Helpers.FirstAsync(ToAsync(0), TestContext.Current.CancellationToken);

        Assert.Equal(0, result);
    }

    [Fact]
    public async Task SingleOrDefaultAsync_NoItems_ReturnsDefault()
    {
        int? result = await TableStorage.Linq.Helpers.SingleOrDefaultAsync(ToAsync(Array.Empty<int?>()), TestContext.Current.CancellationToken);

        Assert.Null(result);
    }
}

public sealed class FuncComparerTests
{
    private sealed record Person(string? Name, int Age);

    [Fact]
    public void Equals_BothNull_ReturnsTrue()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);

        Assert.True(comparer.Equals(null, null));
    }

    [Fact]
    public void Equals_OneNull_ReturnsFalse()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);
        Person person = new("a", 1);

        Assert.False(comparer.Equals(person, null));
        Assert.False(comparer.Equals(null, person));
    }

    [Fact]
    public void Equals_EqualSelection_ReturnsTrueRegardlessOfOtherProperties()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);

        Assert.True(comparer.Equals(new Person("a", 1), new Person("a", 2)));
    }

    [Fact]
    public void Equals_DifferentSelection_ReturnsFalse()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);

        Assert.False(comparer.Equals(new Person("a", 1), new Person("b", 1)));
    }

    [Fact]
    public void Equals_CustomComparer_IsUsed()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name, StringComparer.OrdinalIgnoreCase);

        Assert.True(comparer.Equals(new Person("A", 1), new Person("a", 1)));
    }

    [Fact]
    public void GetHashCode_NullSelection_ReturnsZero()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);

        Assert.Equal(0, comparer.GetHashCode(new Person(null, 1)));
    }

    [Fact]
    public void GetHashCode_EqualSelection_ReturnsSameHash()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);

        Assert.Equal(comparer.GetHashCode(new Person("a", 1)), comparer.GetHashCode(new Person("a", 2)));
    }

    [Fact]
    public void GetHashCode_CustomComparer_IsUsed()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(comparer.GetHashCode(new Person("A", 1)), comparer.GetHashCode(new Person("a", 1)));
    }

    [Fact]
    public void HashSet_UsesSelectionForUniqueness()
    {
        FuncComparer<Person, string?> comparer = FuncComparer.Create<Person, string?>(p => p.Name);
        Person[] people = [new("a", 1), new("a", 2), new("b", 3)];

        Assert.Equal(2, people.Distinct(comparer).Count());
    }
}
