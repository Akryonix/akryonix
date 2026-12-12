using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Database;

/// <summary>
/// Conexión a la base local de Docker para las pruebas de integración.
/// Usa el usuario de la aplicación (akryonix_api) para que el RLS se aplique igual que en producción.
/// Otra base: variable de entorno <c>AKRYONIX_TEST_DB</c> con la cadena de conexión.
/// </summary>
public sealed class DatabaseFixture : IAsyncLifetime
{
    public const string DefaultConnectionString =
        "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev";

    public NpgsqlDataSource DataSource { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        var connectionString = Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString;
        DataSource = NpgsqlDataSource.Create(connectionString);

        try
        {
            await using var connection = await DataSource.OpenConnectionAsync();
        }
        catch (Exception exception)
        {
            throw new InvalidOperationException(
                "No se pudo conectar a la base local. Abre Docker Desktop y levántala con: " +
                "docker compose -f infra/docker-compose.yml up -d",
                exception);
        }
    }

    public async Task DisposeAsync() => await DataSource.DisposeAsync();
}
