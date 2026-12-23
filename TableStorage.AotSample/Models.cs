using System.Text.Json.Serialization;

namespace TableStorage.AotSample;

[TableContext]
public partial class SampleContext
{
    public TableSet<Product> Products { get; set; }
    public TableSet<SampleContact> Contacts { get; set; }
    public BlobSet<Note> Notes { get; set; }
    public BlobSet<SampleAttachment> Attachments { get; set; }
}

[TableDerivedType<SampleFile>]
[TableDerivedType<SampleLink>]
public abstract partial class SampleAttachment
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class SampleFile : SampleAttachment
{
    public partial string FileName { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class SampleLink : SampleAttachment
{
    public partial string Url { get; set; }
}

[TableDerivedType<SampleCustomer>]
[TableDerivedType<SampleSupplier>]
public abstract partial class SampleContact
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class SampleCustomer : SampleContact
{
    public partial string Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class SampleSupplier : SampleContact
{
    public partial string Company { get; set; }
}

[TableSet(PartitionKey = nameof(Folder), RowKey = nameof(Name), SupportBlobs = true, DisableTables = true)]
public partial class Note
{
    public partial string Folder { get; set; }
    public partial string Name { get; set; }
    public partial string Text { get; set; }
    public partial int Version { get; set; }
}

[JsonSerializable(typeof(Note))]
[JsonSerializable(typeof(SampleFile))]
[JsonSerializable(typeof(SampleLink))]
public partial class SampleJsonContext : JsonSerializerContext;

[TableSet(PartitionKey = nameof(Category), RowKey = nameof(Id))]
public partial class Product
{
    public partial string Category { get; set; }
    public partial string Id { get; set; }
    public partial string Name { get; set; }
    public partial int Quantity { get; set; }
}
