using Akryonix.BotIa.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Npgsql;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>Hospeda la API con la base local de pruebas y una clave conocida.</summary>
public sealed class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "integration-test-api-key";

    private const string DefaultConnectionString =
        "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev";

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.ConfigureAppConfiguration((_, configuration) =>
        {
            configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Api:ApiKey"] = ApiKey,
                ["ConnectionStrings:Akryonix"] =
                    Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString,
            });
        });
    }

    /// <summary>Crea un cliente con la autenticación provisional.</summary>
    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }

    /// <summary>Borra un bot creado por una prueba dentro del tenant indicado.</summary>
    public Task DeleteBotAsync(Guid tenantId, Guid botId) =>
        DeleteAsync("DELETE FROM bot_configs WHERE tenant_id = @tenant_id AND id = @id", tenantId, botId);

    /// <summary>Borra un producto creado por una prueba dentro del tenant indicado.</summary>
    public Task DeleteProductAsync(Guid tenantId, Guid productId) =>
        DeleteAsync("DELETE FROM products WHERE tenant_id = @tenant_id AND id = @id", tenantId, productId);

    private static async Task DeleteAsync(string sql, Guid tenantId, Guid id)
    {
        var connectionString = Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString;
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", id);
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
    }
}
