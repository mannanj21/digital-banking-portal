using Npgsql;

namespace Banking.Api.Persistence;

internal static class DatabaseConfiguration
{
    public static string GetConnectionString(IConfiguration configuration)
    {
        var connectionString = configuration.GetConnectionString("Banking");
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            return connectionString;
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = configuration["Database:Host"] ?? "127.0.0.1",
            Port = configuration.GetValue("Database:Port", 5432),
            Database = configuration["Database:Name"] ?? "banking_portal",
            Username = configuration["Database:User"] ?? "banking_runtime",
            Password = configuration["Database:Password"],
            GssEncryptionMode = GssEncryptionMode.Disable,
            Timeout = 3
        }.ConnectionString;
    }
}
