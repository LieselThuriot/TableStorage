using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using TableStorage.Blobs.EntityFrameworkCore;
using TableStorage.EntityFrameworkCore;

namespace TableStorage.Tests.EntityFrameworkCore;

[TableSet(SupportBlobs = true, DisableTables = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobReceipt
{
    [Tag]
    public string? Region { get; set; }
    public string? Description { get; set; }
    public int Amount { get; set; }
}

[TableSet(SupportBlobs = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobInvoice
{
    [Tag]
    public string? Region { get; set; }
    public string? Owner { get; set; }
    public string? Description { get; set; }
    public int Amount { get; set; }
    public bool IsPaid { get; set; }
}

[TableSet(PartitionKey = nameof(CustomPk), RowKey = nameof(CustomRk), SupportBlobs = true)]
[TableSetProperty(typeof(string), "Category", Tag = true)]
public partial class BlobAliasedInvoice
{
    public string? Description { get; set; }
}

[TableSet(SupportBlobs = true)]
public partial class BlobAuditEntry
{
    [Tag]
    public string? Level { get; set; }
    public string? Message { get; set; }
}

[TableSet]
public partial class BlobMixedRecord
{
    public string? Name { get; set; }
    public int Quantity { get; set; }
}

[TableSet]
public partial class BlobPlainEntity
{
    public string? Name { get; set; }
}

public interface IBlobSuffixedContext
{
    public string Suffix { get; }
}

public sealed class BlobIntegrationDbContext(DbContextOptions options, string suffix) : DbContext(options), IBlobSuffixedContext
{
    public string Suffix { get; } = suffix;

    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    public DbSet<BlobAliasedInvoice> AliasedInvoices => Set<BlobAliasedInvoice>();

    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
        modelBuilder.Entity<BlobAliasedInvoice>().ToBlobContainer(AliasedContainerName);
        modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
    }

    public string InvoicesContainerName => $"bsiinvoices{Suffix}";

    public string AliasedContainerName => $"bsialiased{Suffix}";

    public string AuditsContainerName => $"bsiaudits{Suffix}";
}

public sealed class BlobMixedIntegrationDbContext(DbContextOptions options, string suffix) : DbContext(options), IBlobSuffixedContext
{
    public string Suffix { get; } = suffix;

    public DbSet<BlobMixedRecord> Records => Set<BlobMixedRecord>();

    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<BlobMixedRecord>().ToTableStorage(RecordsTableName);
        modelBuilder.Entity<BlobInvoice>().ToBlobContainer(InvoicesContainerName);
        modelBuilder.Entity<BlobAuditEntry>().ToAppendBlobContainer(AuditsContainerName);
    }

    public string RecordsTableName => $"BsiRecords{Suffix}";

    public string InvoicesContainerName => $"bsimixinvoices{Suffix}";

    public string AuditsContainerName => $"bsimixaudits{Suffix}";
}

public sealed class BlobDiDbContext(DbContextOptions<BlobDiDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobInvoice>().ToBlobContainer(ContainerName);

    public static string ContainerName { get; } = $"bsidi{Guid.NewGuid():N}"[..24];
}

public sealed class BlobTagModelDbContext(DbContextOptions<BlobTagModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobInvoice>(entity =>
        {
            entity.ToBlobContainer("bsitagmodel");
            entity.Property(x => x.Owner).IsBlobTag();
        });
}

public sealed class BlobAutoKindModelDbContext(DbContextOptions<BlobAutoKindModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobReceipt> Receipts => Set<BlobReceipt>();
}

public sealed class BlobZeroConfigDbContext(DbContextOptions<BlobZeroConfigDbContext> options) : DbContext(options)
{
    public DbSet<BlobInvoice> BsiZeroConfigInvoices => Set<BlobInvoice>();
}

public sealed class BlobAttributedMixedDbContext(DbContextOptions<BlobAttributedMixedDbContext> options) : DbContext(options)
{
    [TableStorage("BsiAttrMixedRecords")]
    public DbSet<BlobMixedRecord> Records => Set<BlobMixedRecord>();

    [BlobContainer("bsiattrmixedinvoices")]
    public DbSet<BlobInvoice> Invoices => Set<BlobInvoice>();

    [AppendBlobContainer("bsiattrmixedaudits")]
    public DbSet<BlobAuditEntry> Audits => Set<BlobAuditEntry>();
}

public sealed class BlobInvalidModelDbContext(DbContextOptions<BlobInvalidModelDbContext> options) : DbContext(options)
{
    public DbSet<BlobPlainEntity> Plain => Set<BlobPlainEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
        => modelBuilder.Entity<BlobPlainEntity>().ToBlobContainer("bsiinvalid");
}

public sealed class BlobIntegrationModelCacheKeyFactory(ModelCacheKeyFactoryDependencies dependencies) : ModelCacheKeyFactory(dependencies)
{
    public override object Create(DbContext context, bool designTime)
        => (base.Create(context, designTime), (context as IBlobSuffixedContext)?.Suffix ?? string.Empty);
}

public sealed class RecordingBlobSerializer : IBlobSerializer
{
    private static readonly JsonSerializerOptions s_options = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault
    };

    public List<string> Tables { get; } = [];

    public BinaryData Serialize<T>(string table, T entity) where T : IBlobEntity
    {
        Tables.Add(table);
        return BinaryData.FromObjectAsJson(entity, s_options);
    }

    public ValueTask<T?> DeserializeAsync<T>(string table, Stream entity, CancellationToken cancellationToken) where T : IBlobEntity
    {
        Tables.Add(table);
        return JsonSerializer.DeserializeAsync<T>(entity, s_options, cancellationToken);
    }
}