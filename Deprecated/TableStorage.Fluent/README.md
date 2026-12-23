# TableStorage.Fluent (deprecated)

This package is no longer needed. Starting with version 7.0, [TableStorage](https://www.nuget.org/packages/TableStorage) has built-in polymorphic entities. Declare a base class with `[TableDerivedType<T>]` and `[TableDiscriminator]`, then store every derived type in one `TableSet<BaseRecord>` and read it back as the concrete types.

This final release is empty and only depends on `TableStorage`, so existing projects keep working.

## Migrating

1. Remove the `TableStorage.Fluent` package reference.
2. Make sure you reference `TableStorage` 7.0 or later.
3. Replace each `FluentTableEntity<T1, T2>` set with a `TableSet<BaseRecord>` and a shared base class.

```csharp
// Before: TableStorage.Fluent
[TableContext]
public partial class MyTableContext
{
    public TableSet<FluentTableEntity<Customer, Order>> MixedEntities { get; set; }
}

// After: TableStorage 7.0
[TableDerivedType<Customer>]
[TableDerivedType<Order>]
public abstract partial class BaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableContext]
public partial class MyTableContext
{
    public TableSet<BaseRecord> MixedEntities { get; set; }
}

// Reading: pattern match on the concrete type, or filter with OfType<T>()
BaseRecord? record = await context.MixedEntities.GetEntityOrDefaultAsync(pk, rk);
var customers = await context.MixedEntities.OfType<Customer>().ToListAsync();
```

The wire format is identical: the `$type` discriminator, `PartitionKey` and `RowKey` are the same as the ones written by `FluentTableEntity`. Existing data needs no migration.

Use `[TableDiscriminator]` to store the discriminator in a key or another column, and `[TableDerivedType<T>("value")]` to choose custom discriminator values.
