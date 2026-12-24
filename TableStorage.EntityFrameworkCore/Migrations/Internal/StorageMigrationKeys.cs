namespace TableStorage.EntityFrameworkCore.Migrations.Internal;

internal static class StorageMigrationKeys
{
    public const string LockKey = "__MigrationLock";

    public static bool IsInvalidKeyCharacter(char value)
        => value is '/' or '\\' or '#' or '?' || char.IsControl(value);

    public static string Sanitize(string value)
        => string.Create(value.Length, value, static (span, source) =>
        {
            for (int i = 0; i < span.Length; i++)
            {
                span[i] = IsInvalidKeyCharacter(source[i]) ? '_' : source[i];
            }
        });
}