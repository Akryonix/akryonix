using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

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

    /// <summary>Crea un cliente con la autenticaciÃ³n provisional.</summary>
    public HttpClient CreateAuthenticatedClient()
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", ApiKey);
        return client;
    }
}
