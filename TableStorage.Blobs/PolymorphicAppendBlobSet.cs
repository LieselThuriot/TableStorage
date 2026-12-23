using Azure.Storage.Blobs.Specialized;
using TableStorage.Linq;

namespace TableStorage;

internal sealed class PolymorphicAppendBlobSet<TBase> : AppendBlobSet<TBase>
    where TBase : class, IBlobEntity
{
    internal IPolymorphicBlobMapper<TBase> Mapper { get; }

    internal PolymorphicAppendBlobSet(
        BlobStorageFactory factory,
        string tableName,
        BlobOptions options,
        Func<Type, ModelInfo> infoProvider,
        IPolymorphicBlobMapper<TBase> mapper,
        IReadOnlyCollection<string> tags)
        : base(factory, tableName, options, infoProvider, tags)
    {
        Mapper = mapper ?? throw new ArgumentNullException(nameof(mapper));
    }

    public override IFilteredBlobQueryable<TDerived> OfType<TDerived>()
        => BlobSetQueryHelper.CreateHelper(new PolymorphicDerivedBlobSet<TBase, TDerived, AppendBlobClient>(this, Mapper));

    protected override (string PartitionKey, string RowKey) GetEntityKeys(TBase entity)
        => PolymorphicBlobHelpers.ResolveEntityKeys(Mapper, entity);

    protected override BinaryData SerializeEntity(TBase entity, out Dictionary<string, string>? metadata, out Dictionary<string, string>? tags)
    {
        BinaryData data = Mapper.Serialize(Options.Serializer, Name, entity, out string discriminatorValue);
        metadata = new Dictionary<string, string>(1)
        {
            [Mapper.DiscriminatorTagKey] = discriminatorValue
        };
        tags = Options.UseTags ? Mapper.GetTags(entity) : null;
        return data;
    }

    internal override async Task<TBase?> DownloadAsync(AppendBlobClient blob, CancellationToken cancellationToken)
    {
        (TBase? entity, ETag _) = await DownloadWithETagAsync(blob, cancellationToken);
        return entity;
    }

    protected override ValueTask<TBase?> DeserializeContentAsync(AppendBlobClient blob, IDictionary<string, string>? metadata, Stream content, CancellationToken cancellationToken)
    {
        string? discriminator = PolymorphicBlobHelpers.ExtractDiscriminator(Mapper, blob.Name, metadata);
        return Mapper.DeserializeAsync(Options.Serializer, Name, discriminator, content, cancellationToken);
    }

    protected override TBase? DeserializeContentSync(AppendBlobClient blob, IDictionary<string, string>? metadata, BinaryData content)
    {
        string? discriminator = PolymorphicBlobHelpers.ExtractDiscriminator(Mapper, blob.Name, metadata);
        return Mapper.DeserializeSync(Options.Serializer, Name, discriminator, content);
    }
}
