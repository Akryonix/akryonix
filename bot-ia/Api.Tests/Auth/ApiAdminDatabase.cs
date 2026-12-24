using Npgsql;

namespace Akryonix.BotIa.Api.Tests.Auth;

/// <summary>
/// Conexión administrativa SOLO para pruebas (crear cuentas y membresías, ajustar tiempos y limpiar). Exige
/// <c>AKRYONIX_TEST_ADMIN_DB</c> explícita y solo acepta hosts locales (protección B2.1-R1).
/// </summary>
internal static class ApiAdminDatabase
{
    public static string ConnectionString()
    {
        var configured = Environment.GetEnvironmentVariable("AKRYONIX_TEST_ADMIN_DB");
        if (string.IsNullOrWhiteSpace(configured))
        {
            throw new InvalidOperationException(
                "Configura AKRYONIX_TEST_ADMIN_DB explícitamente (PostgreSQL local) para las pruebas de autenticación de la API.");
        }

        var builder = new NpgsqlConnectionStringBuilder(configured) { Pooling = false };
        var hosts = (builder.Host ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (hosts.Length == 0 || hosts.Any(host => host.ToLowerInvariant() is not ("localhost" or "127.0.0.1" or "::1" or "[::1]")))
        {
            throw new InvalidOperationException("Las pruebas de integración solo pueden conectarse a PostgreSQL local.");
        }

        return builder.ConnectionString;
    }

    public static async Task<int> ExecuteAsync(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        return await command.ExecuteNonQueryAsync();
    }

    public static async Task<T?> ScalarAsync<T>(string sql, params (string Name, object? Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString());
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value ?? DBNull.Value);
        }

        var result = await command.ExecuteScalarAsync();
        return result is null or DBNull ? default : (T)result;
    }
}
