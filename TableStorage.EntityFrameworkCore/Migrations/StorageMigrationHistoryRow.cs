namespace TableStorage.EntityFrameworkCore.Migrations;

public sealed record StorageMigrationHistoryRow(string MigrationId, string ProductVersion, DateTimeOffset AppliedAtUtc);