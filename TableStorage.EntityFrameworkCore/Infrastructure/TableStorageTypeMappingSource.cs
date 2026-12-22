using Azure;
using Microsoft.EntityFrameworkCore.Storage;
using TableStorage.EntityFrameworkCore.Storage;

namespace TableStorage.EntityFrameworkCore.Infrastructure;

public sealed class TableStorageTypeMappingSource(TypeMappingSourceDependencies dependencies) : TypeMappingSource(dependencies)
{
    private static readonly HashSet<Type> s_supportedTypes =
    [
        typeof(string),
        typeof(bool),
        typeof(int),
        typeof(long),
        typeof(double),
        typeof(DateTime),
        typeof(DateTimeOffset),
        typeof(Guid),
        typeof(byte[]),
        typeof(BinaryData),
        typeof(ETag)
    ];

    protected override CoreTypeMapping? FindMapping(in TypeMappingInfo mappingInfo)
    {
        Type? clrType = mappingInfo.ClrType;
        if (clrType is null || mappingInfo.ElementTypeMapping is not null)
        {
            return base.FindMapping(mappingInfo);
        }

        Type underlyingType = Nullable.GetUnderlyingType(clrType) ?? clrType;
        if (s_supportedTypes.Contains(underlyingType))
        {
            return new TableStorageTypeMapping(clrType);
        }

        return base.FindMapping(mappingInfo);
    }
}
