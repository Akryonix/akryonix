using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Akryonix.BotIa.Api.Tests.Fakes;
using Akryonix.BotIa.Core.Abstractions;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>
/// Pruebas del endpoint de vista previa. La IA se reemplaza por una falsa: no se llama a Gemini.
/// Usan el bot de ventas del seed (catálogo habilitado), que no se modifica.
/// </summary>
public class PreviewApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid SandboxTenantId = Guid.Parse("00000000-0000-4000-a100-000000000001");
    private static readonly Guid SandboxBotId = Guid.Parse("00000000-0000-4000-c100-000000000001");

    private static string PreviewUrl(Guid botId) => $"/api/tenants/{SandboxTenantId}/bots/{botId}/preview";

    /// <summary>Hospeda la API con el modelo de IA indicado en lugar de Gemini.</summary>
    private WebApplicationFactory<Program> WithLlm(ILlmProvider llmProvider) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<ILlmProvider>();
            services.AddSingleton(llmProvider);
        }));

    private HttpClient AuthenticatedClient(WebApplicationFactory<Program> host)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = factory.OwnerAuthorization(SandboxTenantId);
        return client;
    }

    [Fact]
    public async Task Preview_ValidMessage_ReturnsReplyAndTokens()
    {
        var llm = new StubLlmProvider();
        await using var host = WithLlm(llm);
        using var client = AuthenticatedClient(host);

        var response = await client.PostAsJsonAsync(PreviewUrl(SandboxBotId), new { text = "  ¿Tienen pan integral?  " });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(StubLlmProvider.ReplyText, body.RootElement.GetProperty("text").GetString());
        Assert.Equal(210, body.RootElement.GetProperty("input_tokens").GetInt32());
        Assert.Equal(18, body.RootElement.GetProperty("output_tokens").GetInt32());

        // El mensaje llega a la IA sin espacios sobrantes y con el catálogo en el contexto.
        Assert.NotNull(llm.LastRequest);
        Assert.Equal("¿Tienen pan integral?", llm.LastRequest.UserMessage);
        Assert.Contains("catalogo activo", llm.LastRequest.SystemPrompt, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Preview_EmptyText_ReturnsBadRequestInSpanish(string text)
    {
        var llm = new StubLlmProvider();
        await using var host = WithLlm(llm);
        using var client = AuthenticatedClient(host);

        var response = await client.PostAsJsonAsync(PreviewUrl(SandboxBotId), new { text });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("obligatorio", await response.Content.ReadAsStringAsync());
        Assert.Null(llm.LastRequest);
    }

    [Fact]
    public async Task Preview_UnknownBot_ReturnsNotFoundWithoutCallingTheLlm()
    {
        var llm = new StubLlmProvider();
        await using var host = WithLlm(llm);
        using var client = AuthenticatedClient(host);

        var response = await client.PostAsJsonAsync(PreviewUrl(Guid.NewGuid()), new { text = "Hola" });

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Null(llm.LastRequest);
    }

    [Fact]
    public async Task Preview_LlmFails_ReturnsBadGatewayWithTheReason()
    {
        await using var host = WithLlm(new FailingLlmProvider());
        using var client = AuthenticatedClient(host);

        var response = await client.PostAsJsonAsync(PreviewUrl(SandboxBotId), new { text = "Hola" });

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("503", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Preview_WithoutCredentials_ReturnsUnauthorized()
    {
        var llm = new StubLlmProvider();
        await using var host = WithLlm(llm);
        using var client = host.CreateClient();

        var response = await client.PostAsJsonAsync(PreviewUrl(SandboxBotId), new { text = "Hola" });

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Null(llm.LastRequest);
    }
}
