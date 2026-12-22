namespace TableStorage.EntityFrameworkCore;

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
public class TableDerivedTypeAttribute : Attribute
{
    public TableDerivedTypeAttribute(Type derivedType, object? discriminatorValue = null)
    {
        ArgumentNullException.ThrowIfNull(derivedType);

        DerivedType = derivedType;
        DiscriminatorValue = discriminatorValue;
    }

    public Type DerivedType { get; }

    public object? DiscriminatorValue { get; }
}

[AttributeUsage(AttributeTargets.Class | AttributeTargets.Property, AllowMultiple = true)]
public sealed class TableDerivedTypeAttribute<TDerived>(object? discriminatorValue = null)
    : TableDerivedTypeAttribute(typeof(TDerived), discriminatorValue)
    where TDerived : class;
