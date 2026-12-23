namespace TableStorage;

public interface IPolymorphicEntityMapper<TBase>
    where TBase : class, ITableEntity
{
    public string DiscriminatorColumn { get; }
    public TableDiscriminatorMode? DiscriminatorMode { get; }
    public bool TryGetDiscriminatorValue(Type derivedType, out string? value);
    public IReadOnlyCollection<string> GetDiscriminatorValuesForType(Type targetType);
    public ITableEntity ToTableEntity(TBase entity, bool changesOnly);
    public TBase? FromTableEntity(TableEntity tableEntity);
}
