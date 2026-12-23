using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>
/// Datos inválidos y recursos inexistentes: la API responde 400, 404 o 409 con mensaje en español,
/// nunca 500. Lo que se crea en la base se borra al final de cada prueba.
/// </summary>
public class ValidationApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Guid SandboxTenantId = Guid.Parse("00000000-0000-4000-a100-000000000001");

    private static string ProductsUrl => $"/api/tenants/{SandboxTenantId}/products";

    private static object ProductRequest(
        string? sku = null,
        int priceCents = 100,
        int stockQuantity = 1,
        object? attributes = null,
        string? itemType = null) => new
    {
        Sku = sku,
        Name = "Producto de prueba",
        Description = (string?)null,
        PriceCents = priceCents,
        Currency = "USD",
        StockQuantity = stockQuantity,
        Attributes = attributes ?? new { },
        IsActive = false,
        ItemType = itemType,
    };

    [Fact]
    public async Task CreateProduct_NegativePrice_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(ProductsUrl, ProductRequest(priceCents: -1), JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("precio", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateProduct_NegativeStock_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(ProductsUrl, ProductRequest(stockQuantity: -5), JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("stock", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateProduct_AttributesNotAnObject_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            ProductsUrl, ProductRequest(attributes: new[] { 1, 2 }), JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("atributos", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("invalid")]
    [InlineData("Service")]
    public async Task CreateProduct_InvalidItemType_ReturnsBadRequest(string itemType)
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            ProductsUrl, ProductRequest(itemType: itemType), JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("item_type", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateProduct_ConflictingExplicitAndLegacyItemType_ReturnsBadRequest()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            ProductsUrl,
            ProductRequest(attributes: new { item_type = "service" }, itemType: "product"),
            JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("contradice", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateProduct_DuplicateSku_ReturnsConflict()
    {
        using var client = factory.CreateAuthenticatedClient();
        var sku = $"DUP-{Guid.NewGuid():N}";
        var productId = Guid.Empty;

        try
        {
            var first = await client.PostAsJsonAsync(ProductsUrl, ProductRequest(sku), JsonOptions);
            Assert.Equal(HttpStatusCode.Created, first.StatusCode);
            using var created = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
            productId = created.RootElement.GetProperty("id").GetGuid();

            var second = await client.PostAsJsonAsync(ProductsUrl, ProductRequest(sku), JsonOptions);

            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains("SKU", await second.Content.ReadAsStringAsync());
        }
        finally
        {
            if (productId != Guid.Empty)
            {
                await factory.DeleteProductAsync(SandboxTenantId, productId);
            }
        }
    }

    [Fact]
    public async Task UpdateProduct_UnknownProduct_ReturnsNotFound()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PutAsJsonAsync(
            $"{ProductsUrl}/{Guid.NewGuid()}", ProductRequest($"NF-{Guid.NewGuid():N}"), JsonOptions);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task UpdateBot_UnknownBot_ReturnsNotFound()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = new
        {
            ChannelId = (Guid?)null,
            Name = "Bot inexistente",
            SystemPrompt = "Ayuda al cliente.",
            Tone = "friendly",
            LlmProvider = "gemini",
            LlmModel = "gemini-2.5-flash",
            EnabledTools = new { Catalog = true, Leads = true, Faq = true, Handoff = true },
            BusinessHours = new { },
            IsActive = false,
        };

        var response = await client.PutAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/bots/{Guid.NewGuid()}", request, JsonOptions);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
