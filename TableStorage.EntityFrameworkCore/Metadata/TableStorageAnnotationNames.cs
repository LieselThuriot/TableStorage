namespace TableStorage.EntityFrameworkCore.Metadata;

public static class TableStorageAnnotationNames
{
    public const string Prefix = "TableStorage:";

    public const string StorageKind = Prefix + "StorageKind";
    public const string TableName = Prefix + "TableName";
    public const string PartitionKeyProperty = Prefix + "PartitionKeyProperty";
    public const string RowKeyProperty = Prefix + "RowKeyProperty";
    public const string BlobContainerName = Prefix + "BlobContainerName";
    public const string IsBlobTag = Prefix + "IsBlobTag";

    public const string TableKind = "Table";
    public const string BlobKind = "Blob";
    public const string AppendBlobKind = "AppendBlob";

    public const string DefaultDiscriminatorPropertyName = "$type";
}
