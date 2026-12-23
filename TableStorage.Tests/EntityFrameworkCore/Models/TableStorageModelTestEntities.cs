using System.ComponentModel.DataAnnotations.Schema;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;

namespace TableStorage.Tests.EntityFrameworkCore;

public enum EfOrderStatus
{
    Pending,
    Shipped,
    Delivered
}

[TableSet]
public partial class EfStandardEntity
{
    public string? Name { get; set; }
    public bool IsActive { get; set; }
    public int Quantity { get; set; }
    public long TotalTicks { get; set; }
    public double Score { get; set; }
    public DateTime CreatedUtc { get; set; }
    public DateTimeOffset UpdatedUtc { get; set; }
    public Guid CorrelationId { get; set; }
    public byte[]? RawBytes { get; set; }
    public BinaryData? Payload { get; set; }
    public int? OptionalQuantity { get; set; }
    public DateTimeOffset? OptionalDate { get; set; }
}

[TableSet]
public partial class EfEntityWithIdProperty
{
    public string? Id { get; set; }
    public string? Title { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(OrderId))]
public partial class EfAliasedKeyEntity
{
    public string? Description { get; set; }
}

[TableSet(TrackChanges = true)]
public partial class EfTrackedEntity
{
    public partial string? Title { get; set; }
    public partial int Views { get; set; }
}

[TableSet]
public partial class EfConvertedEntity
{
    public EfOrderStatus Status { get; set; }
    public EfOrderStatus? OptionalStatus { get; set; }
    public decimal Price { get; set; }
    public decimal? Discount { get; set; }
}

[TableSet(DisableTables = true, SupportBlobs = true)]
public partial class EfDisabledTablesEntity
{
    public string? Data { get; set; }
}

public sealed class EfPlainPocoEntity
{
    public string? Id { get; set; }
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableStorage("ClassAttrTable")]
public partial class EfClassTableStorageEntity
{
    public string? Name { get; set; }
}

[TableSet]
[Table("StandardDataAnnotationTable")]
public partial class EfClassDataAnnotationTableEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer]
public partial class EfClassBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer("class-blob-container")]
public partial class EfClassBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[AppendBlobContainer]
public partial class EfClassAppendBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[AppendBlobContainer("class-append-container")]
public partial class EfClassAppendBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfDualPurposeEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropAppendBlobDefaultEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class EfPropAppendBlobNamedEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableStorage("ClassTableForOverride")]
public partial class EfClassTableOverriddenByBlobPropEntity
{
    public string? Name { get; set; }
}

[TableSet(SupportBlobs = true)]
[BlobContainer("class-blob-for-override")]
public partial class EfClassBlobOverriddenByTablePropEntity
{
    public string? Name { get; set; }
}

public abstract class EfTphBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphCustomer : EfTphBaseRecord
{
    public string? CustomerName { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphOrder : EfTphBaseRecord
{
    public double TotalAmount { get; set; }
}

public sealed class EfTphUnattributedDerived : EfTphBaseRecord
{
    public string? Note { get; set; }
}

public abstract class EfTphAliasedBaseRecord
{
    public string TenantId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
    public string? CreatedBy { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(RecordId))]
public partial class EfTphAliasedCustomer : EfTphAliasedBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(RecordId))]
public partial class EfTphAliasedOrder : EfTphAliasedBaseRecord
{
    public double Total { get; set; }
}

[TableSet(PartitionKey = "OrgId", RowKey = nameof(RecordId))]
public partial class EfTphConflictingKeyOrder : EfTphAliasedBaseRecord
{
    public double Total { get; set; }
}

[TableDerivedType<EfTphClassAttrCustomer>]
[TableDerivedType(typeof(EfTphClassAttrOrder), "custom-order")]
public abstract class EfTphClassAttrBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphClassAttrCustomer : EfTphClassAttrBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphClassAttrOrder : EfTphClassAttrBaseRecord
{
    public double Total { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.RowKey)]
[TableDerivedType<EfTphRowKeyAttrCustomer>("CUST")]
[TableDerivedType<EfTphRowKeyAttrOrder>("ORD")]
public abstract class EfTphRowKeyAttrBaseRecord
{
    public string TenantId { get; set; } = string.Empty;
    public string KindKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(KindKey))]
public partial class EfTphRowKeyAttrCustomer : EfTphRowKeyAttrBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(KindKey))]
public partial class EfTphRowKeyAttrOrder : EfTphRowKeyAttrBaseRecord
{
    public double Total { get; set; }
}

[TableDiscriminator(TableDiscriminatorMode.PartitionKey)]
[TableDerivedType<EfTphPartitionKeyAttrCustomer>]
[TableDerivedType<EfTphPartitionKeyAttrOrder>]
public abstract class EfTphPartitionKeyAttrBaseRecord
{
    public string TenantId { get; set; } = string.Empty;
    public string RecordId { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(RecordId))]
public partial class EfTphPartitionKeyAttrCustomer : EfTphPartitionKeyAttrBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(TenantId), RowKey = nameof(RecordId))]
public partial class EfTphPartitionKeyAttrOrder : EfTphPartitionKeyAttrBaseRecord
{
    public double Total { get; set; }
}

[TableDiscriminator("Kind")]
[TableDerivedType<EfTphCustomColAttrCustomer>("C")]
[TableDerivedType<EfTphCustomColAttrOrder>("O")]
public abstract class EfTphCustomColAttrBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphCustomColAttrCustomer : EfTphCustomColAttrBaseRecord
{
    public string? Name { get; set; }
}

[TableSet(PartitionKey = nameof(PartitionKey), RowKey = nameof(RowKey))]
public partial class EfTphCustomColAttrOrder : EfTphCustomColAttrBaseRecord
{
    public double Total { get; set; }
}

[TableDerivedType<EfStandardEntity>]
public abstract class EfTphInvalidDerivedAttrBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}

[TableDerivedType<EfTphSelfDerivedAttrBaseRecord>]
public abstract class EfTphSelfDerivedAttrBaseRecord
{
    public string PartitionKey { get; set; } = string.Empty;
    public string RowKey { get; set; } = string.Empty;
}