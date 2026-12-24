# TableStorage.EntityFrameworkCore

An Entity Framework Core provider for Azure Table Storage. It wraps [TableStorage](https://www.nuget.org/packages/TableStorage), so you get familiar `DbContext`, `DbSet<T>`, and LINQ APIs on top of the source-generated table sets.

## Features

- Map `DbSet<T>` properties to Azure Tables with zero configuration
- Use `[TableSet]` models from TableStorage, with optional key aliases and change tracking
- Change tracking with automatic per-partition, chunked transactions
- `Merge` (partial update) or `Replace` semantics, chosen per `TableOptions`
- Optimistic concurrency through `ETag` and `DbUpdateConcurrencyException`
- A LINQ provider that translates supported queries to server-side OData filters
- Versioned table migrations with `StorageMigration`, including rollback and a distributed lock

## Requirements

- .NET 11 (`net11.0`)
- Entity Framework Core 11
- Entity types must be annotated with `[TableSet]` from TableStorage
- Not compatible with Native AOT. EF Core's query pipeline relies on reflection and runtime code generation.

## Installation

```bash
dotnet add package TableStorage.Core
dotnet add package TableStorage
dotnet add package TableStorage.EntityFrameworkCore
```

## Getting Started

### Define Entities

Models are regular TableStorage models marked with `[TableSet]`. They must be `partial` and have a parameterless constructor.

```csharp
using TableStorage;

[TableSet]
public partial class Customer
{
    public string Name { get; set; }
    public bool Active { get; set; }
}
```

#### Key Aliases

Use `PartitionKey` and `RowKey` on `[TableSet]` to expose friendlier property names:

```csharp
[TableSet(PartitionKey = "Region", RowKey = "CustomerId")]
public partial class Customer
{
    public string Region { get; set; }
    public string CustomerId { get; set; }
    public string Name { get; set; }
}
```

#### Change Tracking

Set `TrackChanges = true` to send only modified properties on updates. Use `[TableSetProperty]` or `partial` properties so the source generator can track them:

```csharp
[TableSet(TrackChanges = true)]
public partial class Customer
{
    public partial string Name { get; set; }
    public partial bool Active { get; set; }
}
```

### Create a DbContext

Derive from `DbContext` and expose a `DbSet<T>` for each entity. No `OnModelCreating` is required. Each `DbSet<T>` maps to a table named after the property.

```csharp
using Microsoft.EntityFrameworkCore;

public class CustomerContext(DbContextOptions<CustomerContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers { get; set; }
}
```

The table name is `Customers` in this example.

### Custom Table Names

You can change the table name in several ways. Use whichever fits your code best.

**`[TableStorage]` attribute** on the `DbSet<T>` property or on the entity class:

```csharp
using TableStorage.EntityFrameworkCore;

public class CustomerContext(DbContextOptions<CustomerContext> options) : DbContext(options)
{
    [TableStorage("CustomerRecords")]
    public DbSet<Customer> Customers { get; set; }
}
```

**`[Table]` attribute** from `System.ComponentModel.DataAnnotations.Schema`:

```csharp
using System.ComponentModel.DataAnnotations.Schema;

[Table("CustomerRecords")]
[TableSet]
public partial class Customer
{
    public string Name { get; set; }
}
```

**Fluent API** with `ToTableStorage`, inside `OnModelCreating`:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Customer>().ToTableStorage("CustomerRecords");
}
```

#### Value Conversions

Use `HasConversion(...)` as you would in any EF Core model. For example, to store an enum as a string:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<Customer>()
        .Property(x => x.Status)
        .HasConversion<string>();
}
```

### Register the DbContext

#### Connection String

```csharp
builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage(builder.Configuration.GetConnectionString("MyConnectionString")));
```

#### Explicit TableServiceClient

```csharp
var client = new TableServiceClient(connectionString);

builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage(client));
```

#### DI-Registered TableServiceClient

If you register a `TableServiceClient` yourself, call the parameterless overload. The context will reuse that client.

```csharp
builder.Services.AddSingleton(new TableServiceClient(connectionString));

builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage());
```

#### Table Options

Every overload accepts a `configureTables` callback that receives a `TableOptions` instance:

```csharp
builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage(connectionString, tables =>
    {
        tables.TableMode = TableUpdateMode.Merge;
        tables.TransactionChunkSize = 100;
    }));
```

| Property | Type | Default | Description |
|----------|------|---------|-------------|
| `TableMode` | `TableUpdateMode` | `Replace` | Update mode: `Merge` or `Replace` |
| `PageSize` | `int?` | `null` | Number of entities per page when querying |
| `CreateTableIfNotExists` | `CreateIfNotExistsMode` | `Once` | `Always`, `Once` (cached), or `Disabled` |
| `TransactionSafety` | `TransactionSafety` | `Enabled` | When `Enabled`, transactions are split by partition key and chunked |
| `TransactionChunkSize` | `int` | `100` | Max operations per transaction batch (must be > 0) |
| `ChangesOnly` | `bool` | `false` | When `true`, only changed properties are sent during updates. Also forces `Merge` mode |
| `OptimizeQueries` | `bool` | `true` | Splits queries with multiple partition key comparisons into per-partition sub-queries |

## Database Lifecycle

Table Storage tables are created and deleted through the standard `DatabaseFacade` methods:

```csharp
await context.Database.EnsureCreatedAsync();

bool reachable = await context.Database.CanConnectAsync();

await context.Database.EnsureDeletedAsync();
```

- `EnsureCreatedAsync` creates every table that maps to a `DbSet<T>` if it does not exist yet.
- `EnsureDeletedAsync` deletes those tables.
- `CanConnectAsync` checks whether the storage account is reachable.

## Migrations

Migrations change tables and entities over time. Each migration is a class that derives from `StorageMigration`. Mark it with `[DbContext(...)]` to bind it to a context, and with `[StorageMigration(...)]` to give it an ID. Migrations run in ordinal order of their ID, so a timestamp prefix keeps them sorted:

```csharp
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.EntityFrameworkCore.Migrations;

[DbContext(typeof(CustomerContext))]
[StorageMigration("20261224120000_InitialCreate")]
public class InitialCreate : StorageMigration
{
    public override void Up(StorageMigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable<Customer>();
    }

    public override void Down(StorageMigrationBuilder migrationBuilder)
    {
        migrationBuilder.DeleteTable<Customer>();
    }
}
```

`Up` declares the operations that apply the migration. `Down` reverts it and is optional. If you don't override `Down`, rolling back past this migration throws `NotSupportedException`. Side effects belong in `Execute(...)` (see below), because every migration is built before the first one runs.

### Disable Runtime Table Creation

When migrations create your tables, turn off the runtime check so the context doesn't create them on its own:

```csharp
builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage(connectionString, tables =>
    {
        tables.CreateTableIfNotExists = CreateIfNotExistsMode.Disabled;
    }));
```

### Running Migrations

Migrations are applied through `DatabaseFacade`:

```csharp
await context.Database.MigrateStorageAsync();

await context.Database.MigrateStorageAsync("20261224120000_InitialCreate");

await context.Database.MigrateStorageAsync(StorageMigration.InitialDatabase); // "0": roll back every applied migration

IEnumerable<string> all = context.Database.GetStorageMigrations();
IEnumerable<string> applied = await context.Database.GetAppliedStorageMigrationsAsync();
IEnumerable<string> pending = await context.Database.GetPendingStorageMigrationsAsync();
```

`MigrateStorageAsync()` applies every pending migration. Passing a migration ID applies up to that migration, or rolls back to it when it is earlier than the current state.

### Migration Operations

Operations are called on the `StorageMigrationBuilder` passed to `Up` and `Down`. The table operations come from `TableStorage.EntityFrameworkCore.Migrations`. Overloads that take `<TEntity>` resolve the table name from the EF Core model.

| Operation | Description |
|-----------|-------------|
| `CreateTable(name)` / `CreateTable<T>()` | Creates a table by name, or the table of an entity |
| `CreateTablesForModel()` | Creates every Table Storage table in the model |
| `DeleteTable(name)` / `DeleteTable<T>()` | Deletes a table |
| `CopyTable(source, target, overwrite)` | Copies a table to a new table |
| `RenameTable(old, new)` | Renames a table |
| `AddProperty<T, TProp>(expr, default, overwrite, filter)` / `AddEntityProperty(table, name, default, overwrite, filter)` | Adds a property with a default value to matching entities |
| `RenameProperty<T>(old, expr, filter)` / `RenameEntityProperty(table, old, new, filter)` | Renames a property on matching entities |
| `RemoveProperty<T>(name or expr, filter)` / `RemoveEntityProperty(table, name, filter)` | Removes a property from matching entities |
| `TransformEntities<T>(transform, filter)` | Rewrites each matching `TableEntity` |
| `Seed<T>(entities, upsert)` / `SeedEntities(table, entities, upsert)` | Writes entities, upserting by default |
| `Execute(action)` | Runs a custom async callback that receives a `StorageMigrationContext` |

> **Note:** Azure Table Storage has no native copy or rename API, so `CopyTable` and `RenameTable` copy every entity client-side. They are best suited for small-to-medium tables; use AzCopy or an offline job for large datasets.

```csharp
public override void Up(StorageMigrationBuilder migrationBuilder)
{
    migrationBuilder.RenameTable("CustomerRecords", "Customers");

    migrationBuilder.AddProperty<Customer, bool>(x => x.Active, defaultValue: true);

    migrationBuilder.Execute(async (context, cancellationToken) =>
    {
        // Custom work that the built-in operations don't cover.
    });
}
```

### Migration Options

Configure migrations on `TableStorageDbContextOptionsBuilder` through the optional `tableStorageOptionsAction` parameter of `UseTableStorage(...)`:

```csharp
builder.Services.AddDbContext<CustomerContext>(options =>
    options.UseTableStorage(connectionString, null, migrations =>
    {
        migrations.MigrationsAssembly(typeof(InitialCreate).Assembly);
        migrations.MigrationsHistoryTable("MigrationHistory");
        migrations.MigrationLockTimeout(TimeSpan.FromSeconds(30));
    }));
```

| Method | Default | Description |
|--------|---------|-------------|
| `MigrationsAssembly(assembly)` / `MigrationsAssembly(name)` | Assembly of the context | Assembly that contains the `StorageMigration` classes |
| `MigrationsHistoryTable(name)` | `EFMigrationsHistory` | Table that records applied migrations. Azure Table names must be 3 to 63 ASCII letters or digits, starting with a letter, so underscores and hyphens are rejected |
| `MigrationLockTimeout(timeout)` | 30 seconds | How long to wait for another process that is migrating |
| `DisableMigrationLock()` | Lock enabled | Turns off the lock that prevents concurrent migrations |

Migrations take a distributed lock so two processes can't migrate the same storage at once. The lock is ETag-based and is renewed while migrations run. It expires after 5 minutes without renewal, so a crashed process doesn't block migrations forever. A process that loses its lock stops with an `InvalidOperationException`. Disable it only if you guarantee a single migrator.

## Persistence

Standard EF Core change tracking applies:

```csharp
context.Customers.Add(new Customer { Region = "EU", CustomerId = "1", Name = "Contoso" });
context.Customers.Update(existing);
context.Customers.Remove(obsolete);

await context.SaveChangesAsync();
```

### Batching

`SaveChangesAsync` groups the pending operations by partition key and submits them as entity group transactions. Transactions are split into chunks of `TransactionChunkSize`. Batches are not atomic across partitions.

> **Note:** Table Storage has no `DbContext`-level transactions. `BeginTransactionAsync` is not supported. Each partition batch is atomic on its own, and nothing spans partitions.

### Merge vs Replace

- `Replace` overwrites the whole entity. Properties that are not set are reset to their default values.
- `Merge` updates only the properties you set. Other properties on the stored entity are kept.

`TableMode` controls the default. `ChangesOnly` forces `Merge` for updates.

### Concurrency

Entities keep their `ETag`. When the stored `ETag` no longer matches the one the context loaded, the update fails with `DbUpdateConcurrencyException`:

```csharp
try
{
    await context.SaveChangesAsync();
}
catch (DbUpdateConcurrencyException)
{
    // Reload the entity and decide how to resolve the conflict.
}
```

## Polymorphic Tables (TPH)

Table-per-hierarchy (TPH) stores several derived types in one table. Declare an abstract base class without `[TableSet]`, put `[TableSet]` on each concrete derived class, and register the derived types with `[TableDerivedType<T>]` (on the base class or on the `DbSet<T>` property). No `OnModelCreating` is required:

```csharp
using TableStorage;
using TableStorage.EntityFrameworkCore;

[TableDerivedType<Customer>]
[TableDerivedType<Order>]
public abstract class BaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class Customer : BaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class Order : BaseRecord
{
    public double Total { get; set; }
}

public class RecordContext(DbContextOptions<RecordContext> options) : DbContext(options)
{
    public DbSet<BaseRecord> Records { get; set; }
}
```

The base type gets the table. Derived types share it, and each row carries a discriminator. By default the discriminator is a `$type` column that holds the concrete class name (`"Customer"`, `"Order"`). Every concrete type must be `[TableSet]`, or model validation fails.

Queries on the base set return the concrete types. Use `OfType<T>()` to narrow a query to one type. If you also expose a derived `DbSet<Customer>`, `FindAsync` on it returns `null` when the row is a different type:

```csharp
List<BaseRecord> everything = await context.Records.ToListAsync();

List<Customer> active = await context.Records.OfType<Customer>()
    .Where(c => c.Name != null)
    .ToListAsync();

BaseRecord? record = await context.Records.FindAsync("EU", "1");
Customer? customer = await context.Customers.FindAsync("EU", "1"); // null if the row is an Order
```

The default `$type` discriminator uses the same wire format as the `TableStorage.Fluent` entities that were deprecated in 7.0, because the `$type` is the type name. A row written through a `DbSet<BaseRecord>` can be read through a `TableSet<BaseRecord>` (and the other way round), and `OfType<T>()` on the table set returns the same concrete types.

### Custom Discriminators

You can choose a different discriminator column or custom discriminator values with `[TableDiscriminator]` and `[TableDerivedType<T>(value)]` on either the base class or the `DbSet<T>` property:

```csharp
[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<Profile>("PROFILE")]
[TableDerivedType<Settings>("SETTINGS")]
public abstract class UserRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}
```

Or on the `DbSet<T>` property (for example, with a custom shadow column name):

```csharp
public class RecordContext(DbContextOptions<RecordContext> options) : DbContext(options)
{
    [TableDiscriminator("Kind")]
    [TableDerivedType<Customer>("C")]
    [TableDerivedType<Order>("O")]
    public DbSet<BaseRecord> Records { get; set; }
}
```

`TableDiscriminatorMode` supports `DollarType` (the default `$type` column), `PartitionKey`, and `RowKey` (including aliased key properties).

You can also configure the discriminator through EF Core's Fluent API in `OnModelCreating`, which takes precedence over attributes:

```csharp
protected override void OnModelCreating(ModelBuilder modelBuilder)
{
    modelBuilder.Entity<BaseRecord>()
        .HasDiscriminator(x => x.PartitionKey)
        .HasValue<Customer>(nameof(Customer))
        .HasValue<Order>(nameof(Order));
}
```

With a `PartitionKey` discriminator, the partition key of each row is the type name, so it can't also group rows by tenant. With a `RowKey` discriminator, each partition holds at most one row per derived type (useful for per-user or per-tenant singletons like `PROFILE` and `SETTINGS`).

## LINQ Queries

Queries run against the table service. Unsupported operators throw an `InvalidOperationException` at translation time.

### Supported Operators

| Operator | Notes |
|----------|-------|
| `FindAsync(partitionKey, rowKey)` | Point read by partition and row key |
| `Where(...)` | Translated to an OData filter. Multiple partition key comparisons are split per partition when `OptimizeQueries` is enabled |
| `Select(...)` | Uses `$select` to retrieve only the required fields |
| `Take(n)` | Maps to a server-side limit |
| `First` / `FirstOrDefault` | |
| `Single` / `SingleOrDefault` | |
| `Any` | |
| `Count` / `LongCount` | |
| `AsNoTracking()` | Skips change tracking for read-only queries |

```csharp
var customer = await context.Customers.FindAsync("EU", "1");

var activeEu = await context.Customers
    .AsNoTracking()
    .Where(x => x.Region == "EU" && x.Active)
    .Take(50)
    .ToListAsync();

var names = await context.Customers
    .Where(x => x.Region == "EU")
    .Select(x => new { x.Name })
    .ToListAsync();

bool any = await context.Customers.AnyAsync(x => x.Active);
int count = await context.Customers.CountAsync(x => x.Region == "EU");
```

### Unsupported Operators

The following operators are not translated to Table Storage queries: `OrderBy` / `ThenBy`, `Skip`, `Join` and `GroupJoin`, `GroupBy`, `Distinct`, `Union`, `Intersect`, `Except`, `Min`, `Max`, `Sum`, `Average`, and `SelectMany`.

Operators that run after `Take` cannot be translated either. If you need to filter results after a `Take`, call `.AsEnumerable()` first to move the rest of the query to the client:

```csharp
var results = context.Customers
    .Take(100)
    .AsEnumerable()
    .Where(x => x.Name.StartsWith("A"));
```

## See Also

- [TableStorage](https://www.nuget.org/packages/TableStorage): the underlying Table Storage context, sets, and source generators
- [TableStorage.Core](https://www.nuget.org/packages/TableStorage.Core): core abstractions and LINQ helpers
- [TableStorage.Blobs.EntityFrameworkCore](https://www.nuget.org/packages/TableStorage.Blobs.EntityFrameworkCore): Block and Append Blob support for EF Core
