namespace TableStorage;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
public class TableDerivedTypeAttribute : Attribute
{
    public TableDerivedTypeAttribute(Type derivedType, object? discriminatorValue = null)
    {
#if NET
        ArgumentNullException.ThrowIfNull(derivedType);
#else
        if (derivedType is null)
        {
            throw new ArgumentNullException(nameof(derivedType));
        }
#endif

        DerivedType = derivedType;
        DiscriminatorValue = discriminatorValue;
    }

    public Type DerivedType { get; }

    public object? DiscriminatorValue { get; }
}

#if NET7_0_OR_GREATER
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
public sealed class TableDerivedTypeAttribute<TDerived>(object? discriminatorValue = null)
    : TableDerivedTypeAttribute(typeof(TDerived), discriminatorValue)
    where TDerived : class;
#endif
