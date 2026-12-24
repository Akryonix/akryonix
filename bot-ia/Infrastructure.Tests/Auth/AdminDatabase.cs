using Npgsql;
using Akryonix.BotIa.Infrastructure.Tests.Database;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Conexión administrativa SOLO para pruebas: crea bases aisladas, aplica migraciones y limpia cuentas globales,
/// a las que el rol de aplicación no tiene acceso. Requiere <c>AKRYONIX_TEST_ADMIN_DB</c> con una cadena explícita
/// hacia la base local de pruebas.
/// </summary>
internal static class AdminDatabase
{
    public static string ConnectionString(string? database = null)
    {
        var configured = Environment.GetEnvironmentVariable("AKRYONIX_TEST_ADMIN_DB");
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "Configura AKRYONIX_TEST_ADMIN_DB explícitamente para ejecutar las pruebas de autenticación.");
        }

        DatabaseFixture.ValidateLocalConnectionString(configured);
        var builder = new NpgsqlConnectionStringBuilder(configured)
        {
            Pooling = false,
        };
        if (database is not null)
        {
            builder.Database = database;
        }

        return builder.ConnectionString;
    }

    /// <summary>Cadena del rol de aplicación (akryonix_api) hacia una base concreta.</summary>
    public static string ApplicationConnectionString(string? database = null)
    {
        var configured = Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB");
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "Configura AKRYONIX_TEST_DB explícitamente para ejecutar las pruebas de autenticación.");
        }

        DatabaseFixture.ValidateLocalConnectionString(configured);
        var builder = new NpgsqlConnectionStringBuilder(configured);
        if (database is not null)
        {
            builder.Database = database;
        }

        return builder.ConnectionString;
    }

    public static void ValidateSameTarget(string administrativeConnectionString, string applicationConnectionString)
    {
        DatabaseFixture.ValidateLocalConnectionString(administrativeConnectionString);
        DatabaseFixture.ValidateLocalConnectionString(applicationConnectionString);
        var administrative = new NpgsqlConnectionStringBuilder(administrativeConnectionString);
        var application = new NpgsqlConnectionStringBuilder(applicationConnectionString);

        if (!string.Equals(
                DatabaseFixture.NormalizeHost(administrative.Host),
                DatabaseFixture.NormalizeHost(application.Host),
                StringComparison.Ordinal)
            || administrative.Port != application.Port
            || !string.Equals(administrative.Database, application.Database, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Las conexiones administrativa y de aplicación deben apuntar a la misma instancia y base PostgreSQL local.");
        }
    }

    public static async Task<NpgsqlConnection> OpenAsync(string? database = null)
    {
        var connection = new NpgsqlConnection(ConnectionString(database));
        await connection.OpenAsync();
        return connection;
    }

    public static async Task<int> ExecuteAsync(string? database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<T> ScalarAsync<T>(string? database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = await OpenAsync(database);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync())!;
    }

    public static string MigrationsDirectory()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "database", "migrations");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new DirectoryNotFoundException("No se encontró database/migrations.");
    }

    /// <summary>Aplica los scripts <c>001</c> a <c>maxMigration</c> (inclusive) sobre la base indicada.</summary>
    public static async Task ApplyMigrationsAsync(string database, int fromMigration, int toMigration)
    {
        foreach (var file in Directory.GetFiles(MigrationsDirectory(), "*.sql").Order(StringComparer.Ordinal))
        {
            var number = int.Parse(Path.GetFileName(file)[..3]);
            if (number < fromMigration || number > toMigration)
            {
                continue;
            }

            await ExecuteAsync(database, await File.ReadAllTextAsync(file));
        }
    }
}
