using TableStorage.Tests.Contexts;
using TableStorage.Tests.Infrastructure;
using TableStorage.Tests.Models;

namespace TableStorage.Tests.Tables;

/// <summary>
/// Tests for basic query operations including filtering, counting, and finding entities
/// Covers both table storage and blob storage query operations
/// </summary>
public sealed class QueryTests(AzuriteFixture azuriteFixture) : AzuriteTestBase(azuriteFixture)
{
    #region Table Storage Query Tests

    [Fact]
    public async Task Table_ToListAsync_ShouldReturnAllModels()
    {
        // Arrange
        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 1,
            MyProperty2 = "test 1"
        }, TestContext.Current.CancellationToken);

        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 2,
            MyProperty2 = "test 2"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model2> models = await Context.Models2.ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEmpty(models);
        Assert.True(models.Count >= 2);
    }

    [Fact]
    public async Task Table_FindAsync_ShouldReturnRequestedEntities()
    {
        // Arrange
        Model2 model1 = new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 1,
            MyProperty2 = "test 1"
        };
        Model2 model2 = new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 2,
            MyProperty2 = "test 2"
        };

        await Context.Models2.UpsertEntityAsync(model1, TestContext.Current.CancellationToken);
        await Context.Models2.UpsertEntityAsync(model2, TestContext.Current.CancellationToken);

        // Act
        List<Model2> findResults = await Context.Models2
            .FindAsync((model1.PartitionKey, model1.PrettyRow), (model2.PartitionKey, model2.PrettyRow))
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(2, findResults.Count);
    }

    [Fact]
    public async Task Table_Where_WithEnumFilters_ShouldFilterCorrectly()
    {
        // Arrange
        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 1,
            MyProperty2 = "test",
            MyProperty7 = ModelEnum.Yes,
            MyProperty8 = ModelEnum.No
        }, TestContext.Current.CancellationToken);

        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 2,
            MyProperty2 = "test2",
            MyProperty7 = ModelEnum.No,
            MyProperty8 = ModelEnum.Yes
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model2> enumFilters = await Context.Models2
            .Where(x => x.MyProperty7 == ModelEnum.Yes && x.MyProperty8 == ModelEnum.No)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEmpty(enumFilters);
        Assert.All(enumFilters, x =>
        {
            Assert.Equal(ModelEnum.Yes, x.MyProperty7);
            Assert.Equal(ModelEnum.No, x.MyProperty8);
        });
    }

    [Fact]
    public async Task Table_CountAsync_ShouldMatchListCount()
    {
        // Arrange
        await Context.Models1.UpsertEntityAsync(new()
        {
            PrettyName = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 1,
            MyProperty2 = "test"
        }, TestContext.Current.CancellationToken);

        await Context.Models1.UpsertEntityAsync(new()
        {
            PrettyName = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 2,
            MyProperty2 = "test2"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model> proxiedList = await Context.Models1
            .Where(x => x.PrettyName == "root" && x.PrettyRow != "")
            .ToListAsync(TestContext.Current.CancellationToken);
        int proxyWorksCount = await Context.Models1
            .Where(x => x.PrettyName == "root" && x.PrettyRow != "")
            .CountAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(proxiedList.Count, proxyWorksCount);
    }

    [Fact]
    public async Task Table_Where_WithVariableValue_ShouldWork()
    {
        // Arrange
        var prettyItem = new { PrettyRow = "test-value" };
        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = prettyItem.PrettyRow,
            MyProperty1 = 1,
            MyProperty2 = "test"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model2> visitorWorks = await Context.Models2
            .Where(x => x.PrettyRow == prettyItem.PrettyRow)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEmpty(visitorWorks);
        Assert.Equal(prettyItem.PrettyRow, visitorWorks[0].PrettyRow);
    }

    [Fact]
    public async Task Table_Where_WithNotEquals_ShouldWork()
    {
        // Arrange
        var prettyItem = new { PrettyRow = "test-value" };
        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = prettyItem.PrettyRow,
            MyProperty1 = 1,
            MyProperty2 = "test"
        }, TestContext.Current.CancellationToken);

        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = "different",
            MyProperty1 = 2,
            MyProperty2 = "test2"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model2> visitorWorks = await Context.Models2
            .Where(x => x.PrettyRow != prettyItem.PrettyRow)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEmpty(visitorWorks);
        Assert.NotEqual(prettyItem.PrettyRow, visitorWorks[0].PrettyRow);
    }

    [Fact]
    public async Task Table_SingleAsync_WithMultipleResults_ShouldThrowInvalidOperationException()
    {
        // Arrange
        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 5,
            MyProperty2 = "test"
        }, TestContext.Current.CancellationToken);

        await Context.Models2.UpsertEntityAsync(new()
        {
            PartitionKey = "root",
            PrettyRow = Guid.NewGuid().ToString("N"),
            MyProperty1 = 5,
            MyProperty2 = "test2"
        }, TestContext.Current.CancellationToken);

        // Act & Assert
        await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            await Context.Models2
                .Where(x => x.PartitionKey == "root")
                .Where(x => x.MyProperty1 > 2)
                .SelectFields(x => x.MyProperty2)
                .SingleAsync(TestContext.Current.CancellationToken);
        });
    }

    #endregion

    #region Blob Storage Query Tests

    [Fact]
    public async Task Blob_FindAsync_WithMultipleKeys_ShouldReturnAllEntities()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId1 = Guid.NewGuid().ToString("N");
        string blobId2 = Guid.NewGuid().ToString("N");

        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId1,
            MyProperty1 = 1,
            MyProperty2 = "test 1"
        }, TestContext.Current.CancellationToken);

        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId2,
            MyProperty1 = 2,
            MyProperty2 = "test 2"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model4> findBlobResults = await Context.Models4Blob
            .FindAsync(("root", blobId1), ("root", blobId2))
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(2, findBlobResults.Count);
    }

    [Fact]
    public async Task Blob_FindAsync_WithSingleKey_ShouldReturnEntity()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId1 = Guid.NewGuid().ToString("N");

        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId1,
            MyProperty1 = 1,
            MyProperty2 = "test 1"
        }, TestContext.Current.CancellationToken);

        // Act
        Model4? findSingleBlobResult = await Context.Models4Blob.FindAsync("root", blobId1, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(findSingleBlobResult);
    }

    [Fact]
    public async Task Blob_GetEntityOrDefaultAsync_WithExistingEntity_ShouldReturnEntity()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId = Guid.NewGuid().ToString("N");
        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId,
            MyProperty1 = 1,
            MyProperty2 = "test 1"
        }, TestContext.Current.CancellationToken);

        // Act
        Model4? blob = await Context.Models4Blob.GetEntityOrDefaultAsync("root", blobId, TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(blob);
        Assert.Equal(1, blob.MyProperty1);
        Assert.Equal("test 1", blob.MyProperty2);
    }

    [Fact]
    public async Task Blob_GetEntityOrDefaultAsync_WithNonExistingEntity_ShouldReturnNull()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);

        // Act
        Model4? blob = await Context.Models4Blob.GetEntityOrDefaultAsync("root", Guid.NewGuid().ToString("N"), TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(blob);
    }

    [Fact]
    public async Task Blob_Where_WithComplexFilter_ShouldFilterByTagsAndProperties()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId = Guid.NewGuid().ToString("N");
        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId,
            MyProperty1 = 2,
            MyProperty2 = "test value"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model4> blobResult = await Context.Models4Blob
            .Where(x => x.PrettyPartition == "root")
            .Where(x => x.PrettyRow == blobId)
            .Where(x => x.MyProperty1 == 2)
            .Where(x => x.MyProperty2 == "test value")
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(blobResult);
        Assert.Equal(2, blobResult[0].MyProperty1);
        Assert.Equal("test value", blobResult[0].MyProperty2);
    }

    [Fact]
    public async Task Blob_Where_WithTagsOnly_ShouldFilterByTags()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId = Guid.NewGuid().ToString("N");
        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId,
            MyProperty1 = 2,
            MyProperty2 = "test value"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model4> blobResult = await Context.Models4Blob
            .Where(x => x.PrettyPartition == "root")
            .Where(x => x.PrettyRow == blobId)
            .Where(x => x.MyProperty1 == 2)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(blobResult);
        Assert.Equal(2, blobResult[0].MyProperty1);
        Assert.Equal("test value", blobResult[0].MyProperty2);
    }

    [Fact]
    public async Task Blob_Where_WithPartitionAndRowKey_ShouldReturnEntity()
    {
        // Arrange
        await Context.Models4Blob.DeleteAllEntitiesAsync("root", TestContext.Current.CancellationToken);
        string blobId = Guid.NewGuid().ToString("N");
        await Context.Models4Blob.AddEntityAsync(new()
        {
            PrettyPartition = "root",
            PrettyRow = blobId,
            MyProperty1 = 2,
            MyProperty2 = "test value"
        }, TestContext.Current.CancellationToken);

        // Act
        List<Model4> blobResult = await Context.Models4Blob
            .Where(x => x.PrettyPartition == "root" && x.PrettyRow == blobId)
            .ToListAsync(TestContext.Current.CancellationToken);

        // Assert
        Assert.Single(blobResult);
        Assert.Equal(2, blobResult[0].MyProperty1);
        Assert.Equal("test value", blobResult[0].MyProperty2);
    }

    #endregion
}
