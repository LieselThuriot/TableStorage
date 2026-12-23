# TableStorage.Blobs.EntityFrameworkCore

An Entity Framework Core provider for Azure Blob Storage. It extends [TableStorage.EntityFrameworkCore](https://www.nuget.org/packages/TableStorage.EntityFrameworkCore) with Azure Block Blob and Append Blob support, so `[TableSet(SupportBlobs = true)]` models can be used through a regular `DbContext`.

## Features

- Map `DbSet<T>` properties to Block Blob or Append Blob containers
- Use blob-only contexts, or mix tables and blobs in the same `DbContext`
- Store the partition key, row key, and tagged properties as blob tags for server-side filtering
- Optimistic concurrency through `ETag` on both Block and Append blobs
- Plug in a custom `IBlobSerializer`

## Requirements

- .NET 11 (`net11.0`)
- Entity Framework Core 11
- [TableStorage.EntityFrameworkCore](../TableStorage.EntityFrameworkCore/README.md)
- Entity types must be annotated with `[TableSet(SupportBlobs = true)]`
- Not compatible with Native AOT. EF Core's query pipeline relies on reflection and runtime code generation.

## Installation

```bash
dotnet add package TableStorage.Core
dotnet add package TableStorage.Blobs
dotnet add package TableStorage.Blobs.RuntimeCompilations
dotnet add package TableStorage.EntityFrameworkCore
dotnet add package TableStorage.Blobs.EntityFrameworkCore
```

## Getting Started

### Define Entities

Mark the model with `SupportBlobs = true`. Use `[Tag]` or `[TableSetProperty(..., Tag = true)]` on properties that you want to query on the server through blob tags.

```csharp
using TableStorage;

[TableSet(SupportBlobs = true)]
[TableSetProperty(typeof(string), "Data", Tag = true)]
public partial class Document
{
    [Tag]
    public partial bool Published { get; set; }

    public partial string Body { get; set; }
}
```

Set `DisableTables = true` for entities that are only stored as blobs. Such entities are never mapped to a table:

```csharp
[TableSet(SupportBlobs = true, DisableTables = true)]
public partial class Attachment
{
    [Tag]
    public partial string ContentType { get; set; }
}
```

### Blob-Only DbContext

When you call `UseBlobStorage(...)` without any table configuration, every `DbSet<T>` whose entity is `[TableSet(SupportBlobs = true)]` maps to a Block Blob container. The container name is the lowercased `DbSet` property name. You don't need `OnModelCreating`.

```csharp
using Microsoft.EntityFrameworkCore;

public class DocumentContext(DbContextOptions<DocumentContext> options) : DbContext(options)
{
    public DbSet<Document> Documents { get; set; }
}
```

This maps `Documents` to a Block Blob container named `documents`.

```csharp
builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage(builder.Configuration.GetConnectionString("MyConnectionString")));
```

### Mixed Table and Blob DbContext

A single `DbContext` can contain both table and blob sets. Use the attributes below on `DbSet<T>` properties, or on entity classes, to choose the storage kind. No `OnModelCreating` is required.

| Attribute | Result |
|-----------|--------|
| `[BlobContainer]` | Block Blob container, named after the lowercased `DbSet` property |
| `[BlobContainer("custom")]` | Block Blob container named `custom` |
| `[AppendBlobContainer]` | Append Blob container, named after the lowercased `DbSet` property |
| `[AppendBlobContainer("custom")]` | Append Blob container named `custom` |
| `[TableStorage("custom")]` | Table named `custom`. Use this to keep a `DbSet<T>` in Table Storage |

```csharp
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;

public class MixedContext(DbContextOptions<MixedContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers { get; set; }

    [BlobContainer]
    public DbSet<Document> Documents { get; set; }

    [AppendBlobContainer("audit-log")]
    public DbSet<AuditEntry> AuditEntries { get; set; }

    [TableStorage("archived-customers")]
    public DbSet<Customer> ArchivedCustomers { get; set; }
}
```

Specifying both `[BlobContainer]` and `[AppendBlobContainer]` on the same property, or on the same class, throws an `InvalidOperationException` during model building.

### Fluent API Overrides

You can also configure the storage kind in `OnModelCreating`:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Document>()
        .ToBlobContainer("documents-v2");

    modelBuilder.Entity<AuditEntry>()
        .ToAppendBlobContainer("audit");

    modelBuilder.Entity<Document>()
        .Property(x => x.ContentType)
        .IsBlobTag();
}
```

`IsBlobTag()` marks a property as a tag without using `[Tag]`. It also accepts `IsBlobTag(false)` to turn the tag off for a property that the attributes would otherwise tag.

#### Precedence

When several sources configure the same entity, the first match wins:

1. Fluent API (`ToBlobContainer`, `ToAppendBlobContainer`, `IsBlobTag`)
2. `[BlobContainer]`, `[AppendBlobContainer]`, or `[TableStorage]` on the `DbSet<T>` property
3. `[BlobContainer]` or `[AppendBlobContainer]` on the entity class
4. Convention (lowercased `DbSet` property name)

### Registration

#### Connection String

For a blob-only context, call `UseBlobStorage` with a connection string:

```csharp
builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage(connectionString));
```

When you use both tables and blobs, chain `UseTableStorage` and `UseBlobStorage` on the same options builder:

```csharp
builder.Services.AddDbContext<MixedContext>(options =>
    options
        .UseTableStorage(connectionString)
        .UseBlobStorage(connectionString));
```

#### Explicit BlobServiceClient

```csharp
var client = new BlobServiceClient(connectionString);

builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage(client));
```

#### DI-Registered BlobServiceClient

If you register a `BlobServiceClient` yourself, call the parameterless overload. The context will reuse that client.

```csharp
builder.Services.AddSingleton(new BlobServiceClient(connectionString));

builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage());
```

#### Blob Options

Every overload accepts a `configureBlobs` callback that receives a `BlobOptions` instance:

```csharp
builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage(connectionString, blobs =>
    {
        blobs.UseTags = true;
        blobs.CreateContainerIfNotExists = CreateIfNotExistsMode.Once;
    }));
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `CreateContainerIfNotExists` | `CreateIfNotExistsMode` | `Once` | `Always`, `Once` (cached), or `Disabled` |
| `Serializer` | `IBlobSerializer` | STJ-based | Custom blob serializer implementation |
| `UseTags` | `bool` | `true` | Store partition/row key and tagged properties as blob tags |

#### Custom Serializer

By default, blobs are serialized with `System.Text.Json`. To use a different format, implement `IBlobSerializer` and assign it to `Serializer`:

```csharp
builder.Services.AddDbContext<DocumentContext>(options =>
    options.UseBlobStorage(connectionString, blobs =>
    {
        blobs.Serializer = new ProtoBufSerializer();
    }));
```

For Native AOT scenarios, you can pass a `JsonSerializerContext` through `AotJsonBlobSerializer`:

```csharp
blobs.Serializer = new AotJsonBlobSerializer(MyJsonSerializerContext.Default);
```

## Queries

Blob queries use the same LINQ surface as the table provider. The provider decides how to run each query:

- **Point reads:** A query that filters on the partition key and row key reads the blob directly by name. No listing is needed.
- **Server-side tag queries:** When `UseTags` is enabled, filters on tagged properties are sent to the blob service as tag queries.
- **Hybrid tag and runtime queries:** Filters that the blob service cannot evaluate are applied client-side after the server-side tag filter. Installing `TableStorage.Blobs.RuntimeCompilations` allows arbitrary expressions to be compiled at runtime for this step.

```csharp
var document = await context.Documents.FindAsync("partitionKey", "rowKey");

var published = await context.Documents
    .Where(x => x.Published)
    .ToListAsync();
```

> **Note:** Tag queries only run on the server when `UseTags` is `true` (the default). Filters on untagged properties fall back to client-side evaluation.

## Polymorphic Blobs (TPH)

A single `DbSet<TBase>` can hold several blob types that share one container. Mark the base class with `[TableDerivedType<T>]` and each concrete derived type with `[TableSet(SupportBlobs = true)]`. No `OnModelCreating` is needed:

```csharp
[TableDerivedType<ReceiptBlob>]
[TableDerivedType<InvoiceBlob>]
public abstract partial class DocumentBlob
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class ReceiptBlob : DocumentBlob
{
    [Tag]
    public string? Region { get; set; }
    public decimal Total { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey), SupportBlobs = true, DisableTables = true)]
public partial class InvoiceBlob : DocumentBlob
{
    [Tag]
    public string? Region { get; set; }
    public bool IsPaid { get; set; }
}

public class DocumentBlobContext(DbContextOptions<DocumentBlobContext> options) : DbContext(options)
{
    public DbSet<DocumentBlob> Documents { get; set; }
}
```

Reading the set returns the concrete type for each blob. Use `OfType<T>()` to query one derived type:

```csharp
var invoices = await context.Documents
    .OfType<InvoiceBlob>()
    .Where(x => x.Region == "north")
    .ToListAsync();
```

The discriminator is chosen by `[TableDiscriminator]` on the base class:

| Mode | Stored in | Value |
|------|-----------|-------|
| Default (`$type`) | `type` blob tag, or `type` metadata when `UseTags` is `false` | Derived type name, or the value given to `[TableDerivedType<T>("value")]` |
| `TableDiscriminatorMode.PartitionKey` | Blob name partition (`partition` tag) | Derived type name, or the configured value |
| `TableDiscriminatorMode.RowKey` | Blob name row (`row` tag) | Derived type name, or the configured value |

The discriminator is never written into the blob's JSON payload. With the default mode, a blob's `type` tag is what identifies its concrete type, so a custom `IBlobSerializer` can change the payload format without affecting polymorphic reads.

Polymorphic blobs are wire compatible with `TableContext`. A `BlobSet<TBase>` on a `[TableContext]` reads and writes the same blobs, with the same tags and metadata, as the EF Core `DbSet<TBase>`. Both can share a container, so a blob written by one can be read and updated by the other.

## Concurrency

Block and Append blobs both keep their `ETag`. When the stored `ETag` no longer matches the one the context loaded, the update fails with `DbUpdateConcurrencyException`:

```csharp
try
{
    await context.SaveChangesAsync();
}
catch (DbUpdateConcurrencyException)
{
    // Reload the blob and decide how to resolve the conflict.
}
```

Append blobs are written by appending to the existing content. `ETag` checks apply to those appends in the same way.

## See Also

- [TableStorage.EntityFrameworkCore](https://www.nuget.org/packages/TableStorage.EntityFrameworkCore): the EF Core provider this package extends
- [TableStorage.Blobs](https://www.nuget.org/packages/TableStorage.Blobs): the underlying Blob Storage context, sets, and serializers
- [TableStorage.Blobs.RuntimeCompilations](https://www.nuget.org/packages/TableStorage.Blobs.RuntimeCompilations): runtime LINQ compilation for blob queries
