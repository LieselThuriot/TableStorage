# TableStorage.Fluent.Extended (deprecated)

This package is no longer needed. Starting with version 7.0, [TableStorage](https://www.nuget.org/packages/TableStorage) has built-in polymorphic entities. A `TableSet<BaseRecord>` can store any number of derived types, so the 2 to 16 type limit of the fluent entities no longer applies.

This final release is empty and only depends on `TableStorage`, so existing projects keep working.

## Migrating

1. Remove the `TableStorage.Fluent.Extended` package reference.
2. Make sure you reference `TableStorage` 7.0 or later.
3. Declare a base class with `[TableDerivedType<T>]` for each type and use `TableSet<BaseRecord>` instead of `FluentTableEntity<T1, ..., Tn>`.

```csharp
[TableDerivedType<Customer>]
[TableDerivedType<Order>]
[TableDerivedType<Invoice>]
[TableDerivedType<Shipment>]
[TableDerivedType<Return>]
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
```

The `$type`, `PartitionKey` and `RowKey` wire format is the same as the one written by the fluent entities, so existing data needs no migration.

The `TABLESTORAGE_FLUENT_EXTENDED` compilation symbol and `[assembly: TableStorage.Fluent.GenerateFluentEntities(...)]` are no longer used.
