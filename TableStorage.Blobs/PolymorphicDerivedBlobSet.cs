using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using System.Runtime.CompilerServices;
using TableStorage.Linq;

namespace TableStorage;

internal sealed class PolymorphicDerivedBlobSet<TBase, TDerived, TClient> : BaseBlobSet<TDerived, TClient>
    where TBase : class, IBlobEntity
    where TDerived : class, TBase
    where TClient : BlobBaseClient
{
    private readonly BaseBlobSet<TBase, TClient> _parent;
    private readonly IPolymorphicBlobMapper<TBase> _mapper;
    private readonly IReadOnlyCollection<string> _discriminatorValues;
    private readonly HashSet<string> _discriminatorValueSet;

    internal PolymorphicDerivedBlobSet(
        BaseBlobSet<TBase, TClient> parent,
        IPolymorphicBlobMapper<TBase> mapper)
        : base(parent.ContainerClient, parent.SyncContainerClient, parent.Name, parent.Options, parent.InfoProvider, parent.Tags)
    {
        _parent = parent;
        _mapper = mapper;
        _discriminatorValues = mapper.GetDiscriminatorValuesForType(typeof(TDerived));
        _discriminatorValueSet = [with(_discriminatorValues, StringComparer.Ordinal)];
    }

    public override IFilteredBlobQueryable<TSubDerived> OfType<TSubDerived>()
        => _parent.OfType<TSubDerived>();

    protected internal override TClient GetClient(BlobContainerClient containerClient, string id)
        => _parent.GetClient(containerClient, id);

    protected override (string PartitionKey, string RowKey) GetEntityKeys(TDerived entity)
        => PolymorphicBlobHelpers.ResolveEntityKeys(_mapper, entity);

    protected override Task Upload(TClient blob, TDerived entity, CancellationToken cancellationToken)
        => _parent.UploadCoreAsync(blob, entity, cancellationToken);

    protected override Task<ETag> UploadWithConditionsAsync(TClient blob, TDerived entity, BlobRequestConditions conditions, CancellationToken cancellationToken)
        => _parent.UploadWithConditionsCoreAsync(blob, entity, conditions, cancellationToken);

    protected override ETag UploadWithConditions(TClient blob, TDerived entity, BlobRequestConditions conditions)
        => _parent.UploadWithConditionsCore(blob, entity, conditions);

    internal override async Task<TDerived?> DownloadAsync(TClient blob, CancellationToken cancellationToken)
    {
        if (_discriminatorValues.Count == 0)
        {
            return default;
        }

        TBase? entity = await _parent.DownloadAsync(blob, cancellationToken);
        return entity as TDerived;
    }

    internal override async Task<(TDerived? Entity, ETag ETag)> DownloadWithETagAsync(TClient blob, CancellationToken cancellationToken)
    {
        if (_discriminatorValues.Count == 0)
        {
            return (default, default);
        }

        (TBase? entity, ETag etag) = await _parent.DownloadWithETagAsync(blob, cancellationToken);
        return (entity as TDerived, etag);
    }

    internal override (TDerived? Entity, ETag ETag) DownloadWithETag(TClient blob)
    {
        if (_discriminatorValues.Count == 0)
        {
            return (default, default);
        }

        (TBase? entity, ETag etag) = _parent.DownloadWithETag(blob);
        return (entity as TDerived, etag);
    }

    internal override async IAsyncEnumerable<(TClient client, LazyAsync<TDerived?> entity)> IterateAllBlobs([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_discriminatorValues.Count == 0)
        {
            yield break;
        }

        BlobContainerClient container = await ContainerClient;

        if (Options.UseTags)
        {
            foreach (string discValue in _discriminatorValues)
            {
                string tagFilter = PolymorphicBlobHelpers.FormatTagEquality(_mapper.DiscriminatorTagKey, discValue);
                await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(tagFilter, cancellationToken))
                {
                    TClient client = GetClient(container, blob.BlobName);
                    yield return (client, new(() => DownloadAsync(client, cancellationToken)));
                }
            }

            yield break;
        }

        if (_mapper.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            foreach (string discValue in _discriminatorValues)
            {
                string prefix = discValue + "/";
                await foreach (BlobItem blob in container.GetBlobsAsync(BlobTraits.None, BlobStates.None, prefix: prefix, cancellationToken: cancellationToken))
                {
                    TClient client = GetClient(container, blob.Name);
                    yield return (client, new(() => DownloadAsync(client, cancellationToken)));
                }
            }

            yield break;
        }

        BlobTraits traits = _mapper.DiscriminatorMode == TableDiscriminatorMode.RowKey
            ? BlobTraits.None
            : BlobTraits.Metadata;

        await foreach (BlobItem blob in container.GetBlobsAsync(traits, BlobStates.None, cancellationToken: cancellationToken))
        {
            if (!MatchesDiscriminator(blob))
            {
                continue;
            }

            TClient client = GetClient(container, blob.Name);
            yield return (client, new(() => DownloadAsync(client, cancellationToken)));
        }
    }

    internal override async IAsyncEnumerable<BlobItem> GetAllBlobItemsAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (_discriminatorValues.Count == 0)
        {
            yield break;
        }

        BlobContainerClient container = await ContainerClient;
        BlobTraits traits = GetListingTraits();

        await foreach (BlobItem blob in container.GetBlobsAsync(traits, BlobStates.None, cancellationToken: cancellationToken))
        {
            if (!MatchesDiscriminator(blob))
            {
                continue;
            }

            yield return blob;
        }
    }

    internal override async IAsyncEnumerable<(TClient client, LazyAsync<TDerived?> entity)> IterateBlobsByTag(string filter, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (!Options.UseTags)
        {
            throw new InvalidOperationException("Tags is disabled yet we ended up in a tags call");
        }

        if (_discriminatorValues.Count == 0)
        {
            yield break;
        }

        BlobContainerClient container = await ContainerClient;
        bool filterAlreadyHasDiscriminatorKey = ContainsTagKey(filter, _mapper.DiscriminatorTagKey);

        if (filterAlreadyHasDiscriminatorKey)
        {
            await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(filter, cancellationToken))
            {
                if (!MatchesDiscriminator(blob))
                {
                    continue;
                }

                TClient client = GetClient(container, blob.BlobName);
                yield return (client, new(() => DownloadAsync(client, cancellationToken)));
            }

            yield break;
        }

        foreach (string discValue in _discriminatorValues)
        {
            string combinedFilter = $"{PolymorphicBlobHelpers.FormatTagEquality(_mapper.DiscriminatorTagKey, discValue)} and {filter}";
            await foreach (TaggedBlobItem blob in container.FindBlobsByTagsAsync(combinedFilter, cancellationToken))
            {
                TClient client = GetClient(container, blob.BlobName);
                yield return (client, new(() => DownloadAsync(client, cancellationToken)));
            }
        }
    }

    private BlobTraits GetListingTraits()
    {
        if (Options.UseTags)
        {
            return BlobTraits.Tags;
        }

        return _mapper.DiscriminatorMode is TableDiscriminatorMode.PartitionKey or TableDiscriminatorMode.RowKey
            ? BlobTraits.None
            : BlobTraits.Metadata;
    }

    private bool MatchesDiscriminator(TaggedBlobItem blob)
    {
        if (_mapper.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            return _discriminatorValueSet.Contains(BlobId.Parse(blob.BlobName).PartitionKey);
        }

        if (_mapper.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            return _discriminatorValueSet.Contains(BlobId.Parse(blob.BlobName).RowKey);
        }

        return blob.Tags is not null
            && blob.Tags.TryGetValue(_mapper.DiscriminatorTagKey, out string? tagVal)
            && _discriminatorValueSet.Contains(tagVal);
    }

    private bool MatchesDiscriminator(BlobItem blob)
    {
        if (_mapper.DiscriminatorMode == TableDiscriminatorMode.PartitionKey)
        {
            return _discriminatorValueSet.Contains(BlobId.Parse(blob.Name).PartitionKey);
        }

        if (_mapper.DiscriminatorMode == TableDiscriminatorMode.RowKey)
        {
            return _discriminatorValueSet.Contains(BlobId.Parse(blob.Name).RowKey);
        }

        if (Options.UseTags && blob.Tags is not null && blob.Tags.TryGetValue(_mapper.DiscriminatorTagKey, out string? tagVal))
        {
            return _discriminatorValueSet.Contains(tagVal);
        }

        if (PolymorphicBlobHelpers.TryGetMetadataValue(blob.Metadata, _mapper.DiscriminatorTagKey, out string? metaVal) && metaVal is not null)
        {
            return _discriminatorValueSet.Contains(metaVal);
        }

        return false;
    }

    private static bool ContainsTagKey(string filter, string tagKey)
    {
        if (string.IsNullOrEmpty(filter))
        {
            return false;
        }

        if (filter.IndexOf($"\"{tagKey}\"", StringComparison.Ordinal) >= 0)
        {
            return true;
        }

        if (tagKey is PartitionTagConstant or RowTagConstant)
        {
            return filter.IndexOf(tagKey + " ", StringComparison.Ordinal) >= 0
                || filter.IndexOf(tagKey + "=", StringComparison.Ordinal) >= 0;
        }

        return false;
    }
}
