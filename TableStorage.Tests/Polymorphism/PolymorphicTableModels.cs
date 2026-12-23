using Microsoft.EntityFrameworkCore;

namespace TableStorage.Tests.Polymorphism;

[TableDerivedType<PolyCustomer>]
[TableDerivedType<PolyOrder>]
public abstract partial class PolyBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomer : PolyBaseRecord
{
    public string? Name { get; set; }
    public int Credit { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyOrder : PolyBaseRecord
{
    public double Total { get; set; }
    public int Items { get; set; }
}

[TableContext]
public partial class PolyTableContext
{
    public TableSet<PolyBaseRecord> Records { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
[TableDerivedType<PolyPartitionCustomer>]
[TableDerivedType<PolyPartitionOrder>]
public abstract partial class PolyPartitionBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyPartitionCustomer : PolyPartitionBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyPartitionOrder : PolyPartitionBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyPartitionContext
{
    public TableSet<PolyPartitionBaseRecord> PartitionRecords { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<PolyRowKeyCustomer>]
[TableDerivedType<PolyRowKeyOrder>]
public abstract partial class PolyRowKeyBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyRowKeyCustomer : PolyRowKeyBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyRowKeyOrder : PolyRowKeyBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyRowKeyContext
{
    public TableSet<PolyRowKeyBaseRecord> RowKeyRecords { get; set; }
}

[TableDiscriminator("CustomKind")]
[TableDerivedType<PolyCustomKindCustomer>("custom_val")]
[TableDerivedType<PolyCustomKindOrder>("order_val")]
public abstract partial class PolyCustomKindBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomKindCustomer : PolyCustomKindBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyCustomKindOrder : PolyCustomKindBaseRecord
{
    public double Total { get; set; }
}

[TableContext]
public partial class PolyCustomKindContext
{
    public TableSet<PolyCustomKindBaseRecord> CustomKindRecords { get; set; }
}

[TableDerivedType<PolyTrackedNote>]
public abstract partial class PolyTrackedBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(TrackChanges = true, PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class PolyTrackedNote : PolyTrackedBaseRecord
{
    public partial string? Text { get; set; }
    public partial string? Owner { get; set; }
}

[TableContext]
public partial class PolyTrackedContext
{
    public TableSet<PolyTrackedBaseRecord> TrackedRecords { get; set; }
}

public sealed class PolyEfDbContext(DbContextOptions options) : DbContext(options)
{
    public DbSet<PolyBaseRecord> Records => Set<PolyBaseRecord>();
}