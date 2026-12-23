using System.Text.Json;
using System.Text.Json.Serialization;
using Azure;
using Azure.Storage.Blobs;
using Microsoft.EntityFrameworkCore;
using TableStorage.Blobs.EntityFrameworkCore;

namespace TableStorage.Tests.Polymorphism;

[TableDerivedType<PolyBlobCustomer>]
[TableDerivedType<PolyBlobOrder>]
public abstract partial class PolyBlobBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;

    [JsonIgnore]
    public ETag ETag { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobCustomer : PolyBlobBase
{
    [Tag]
    public string? Region { get; set; }
    public string? Name { get; set; }
    public int Credit { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobOrder : PolyBlobBase
{
    [Tag]
    public string? Region { get; set; }
    public double Total { get; set; }
    public int Items { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
[TableDerivedType<PolyBlobPartitionCustomer>]
[TableDerivedType<PolyBlobPartitionOrder>]
public abstract partial class PolyBlobPartitionBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobPartitionCustomer : PolyBlobPartitionBase
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobPartitionOrder : PolyBlobPartitionBase
{
    public double Total { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<PolyBlobRowCustomer>]
[TableDerivedType<PolyBlobRowOrder>]
public abstract partial class PolyBlobRowBase
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobRowCustomer : PolyBlobRowBase
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class PolyBlobRowOrder : PolyBlobRowBase
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyBlobContext
{
    public BlobSet<PolyBlobBase> PolyBlobs { get; set; }
    public AppendBlobSet<PolyBlobBase> PolyAppendBlobs { get; set; }
}

[TableContext]
public partial class PolyBlobDiscriminatorContext
{
    public BlobSet<PolyBlobPartitionBase> PolyPartitionBlobs { get; set; }
    public BlobSet<PolyBlobRowBase> PolyRowBlobs { get; set; }
}

public sealed class PolyBlobEfBlockContext(DbContextOptions<PolyBlobEfBlockContext> options) : DbContext(options)
{
    [BlobContainer("polyblobs")]
    public DbSet<PolyBlobBase> PolyBlobs => Set<PolyBlobBase>();
}

public sealed class PolyBlobEfAppendContext(DbContextOptions<PolyBlobEfAppendContext> options) : DbContext(options)
{
    [AppendBlobContainer("polyefappends")]
    public DbSet<PolyBlobBase> PolyEfAppends => Set<PolyBlobBase>();
}

public sealed class PolyBlobSerializer : IBlobSerializer
{
    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.Web);

    public List<string> Payloads { get; } = [];

    public BinaryData Serialize<T>(string table, T entity) where T : IBlobEntity
    {
        BinaryData data = BinaryData.FromObjectAsJson(entity, s_options);
        Payloads.Add(data.ToString());
        return data;
    }

    public ValueTask<T?> DeserializeAsync<T>(string table, Stream entity, CancellationToken cancellationToken) where T : IBlobEntity
        => JsonSerializer.DeserializeAsync<T>(entity, s_options, cancellationToken);
}