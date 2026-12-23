# TableStorage.Fluent.RuntimeCompilations (deprecated)

This package is no longer needed. Starting with version 7.0, [TableStorage.RuntimeCompilations](https://www.nuget.org/packages/TableStorage.RuntimeCompilations) compiles LINQ queries on polymorphic `TableSet<BaseRecord>` sets, including `OfType<T>()` queries, so there is no separate fluent package to install.

This final release is empty and only depends on `TableStorage.RuntimeCompilations`, so existing projects keep working.

## Migrating

1. Remove the `TableStorage.Fluent.RuntimeCompilations` package reference.
2. Reference `TableStorage.RuntimeCompilations` 7.0 or later.
3. Remove the `EnableFluentCompilationAtRuntime()` call. Polymorphic `TableSet<BaseRecord>` sets need no registration.

```csharp
// Before: TableStorage.Fluent.RuntimeCompilations
services.AddMyTableContext(connectionString, configure: x => x.EnableFluentCompilationAtRuntime());

// After: TableStorage.RuntimeCompilations 7.0
services.AddMyTableContext(connectionString);
```

The `TableStorage.Fluent` entities are replaced by polymorphic entities in `TableStorage` 7.0, which use the same `$type`, `PartitionKey` and `RowKey` wire format. See the [TableStorage.Fluent deprecation notice](https://www.nuget.org/packages/TableStorage.Fluent) for the migration example.
