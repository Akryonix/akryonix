using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Conexión administrativa SOLO para pruebas: crea bases aisladas, aplica migraciones y limpia cuentas globales,
/// a las que el rol de aplicación no tiene acceso. Se configura con <c>AKRYONIX_TEST_ADMIN_DB</c> (cadena de la base
/// de pruebas); por defecto usa el administrador del entorno local de Docker (contraseña de desarrollo).
/// </summary>
internal static class AdminDatabase
{
    private const string DefaultConnectionString =
        "Host=localhost;Port=5433;Database=akryonix;Username=postgres;Password=postgres_dev;Pooling=false";

    public static string ConnectionString(string? database = null)
    {
        var builder = new NpgsqlConnectionStringBuilder(
            Environment.GetEnvironmentVariable("AKRYONIX_TEST_ADMIN_DB") ?? DefaultConnectionString)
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
    public static string ApplicationConnectionString(string database)
    {
        var builder = new NpgsqlConnectionStringBuilder(ConnectionString(database))
        {
            Username = "akryonix_api",
            Password = Environment.GetEnvironmentVariable("AKRYONIX_API_PASSWORD") ?? "akryonix_api_dev",
        };
        return builder.ConnectionString;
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
