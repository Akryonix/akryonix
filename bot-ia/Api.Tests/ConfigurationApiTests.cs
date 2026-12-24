using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Akryonix.BotIa.Api.Tests;

public class ConfigurationApiTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private static readonly Guid SandboxTenantId =
        Guid.Parse("00000000-0000-4000-a100-000000000001");

    private static readonly Guid SandboxChannelId =
        Guid.Parse("00000000-0000-4000-b100-000000000001");

    private static readonly Guid SandboxBotId =
        Guid.Parse("00000000-0000-4000-c100-000000000001");

    private static readonly Guid OtherTenantId =
        Guid.Parse("00000000-0000-4000-a000-000000000001");

    [Fact]
    public async Task GetBots_WithoutCredentials_ReturnsUnauthorized()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync($"/api/tenants/{SandboxTenantId}/bots");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task GetOpenApi_WithoutCredentials_ReturnsGeneratedDocument()
    {
        using var client = factory.CreateClient();

        var response = await client.GetAsync("/openapi/v1.json");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("/api/tenants/{tenantId}/bots", body);
        Assert.Contains("/api/tenants/{tenantId}/products", body);
    }

    [Fact]
    public async Task CreateThenGetBot_ValidConfiguration_ReturnsCreatedBot()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = ValidBotRequest(channelId: null, isActive: false);
        var botId = Guid.Empty;

        try
        {
            var create = await client.PostAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/bots",
                request,
                JsonOptions);

            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            botId = created.RootElement.GetProperty("id").GetGuid();

            var get = await client.GetAsync($"/api/tenants/{SandboxTenantId}/bots/{botId}");

            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            using var loaded = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            Assert.Equal("Bot API", loaded.RootElement.GetProperty("name").GetString());
            Assert.Equal(SandboxTenantId, loaded.RootElement.GetProperty("tenant_id").GetGuid());
        }
        finally
        {
            if (botId != Guid.Empty)
            {
                await factory.DeleteBotAsync(SandboxTenantId, botId);
            }
        }
    }

    [Fact]
    public async Task CreateBot_InvalidSchedule_ReturnsBadRequestWithSpanishMessage()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = new
        {
            ChannelId = (Guid?)null,
            Name = "Bot inválido",
            SystemPrompt = "Ayuda.",
            Tone = "friendly",
            LlmProvider = "gemini",
            LlmModel = "gemini-2.5-flash",
            EnabledTools = new { Catalog = true },
            BusinessHours = new
            {
                TimeZone = "America/Guayaquil",
                Days = new { Monday = new[] { new { Open = "18:00", Close = "08:00" } } },
                OutOfHoursMessage = "Cerrado.",
            },
            IsActive = false,
        };

        var response = await client.PostAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/bots",
            request,
            JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("apertura", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task CreateBot_NameExceedsDatabaseLength_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = new
        {
            ChannelId = (Guid?)null,
            Name = new string('n', 121),
            SystemPrompt = "Ayuda.",
            Tone = "friendly",
            LlmProvider = "gemini",
            LlmModel = "gemini-2.5-flash",
            EnabledTools = new { Catalog = true },
            BusinessHours = new { },
            IsActive = false,
        };

        var response = await client.PostAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/bots",
            request,
            JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("120 caracteres", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateBot_ProviderIsNotGemini_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = new
        {
            ChannelId = (Guid?)null,
            Name = "Bot proveedor inválido",
            SystemPrompt = "Ayuda.",
            Tone = "friendly",
            LlmProvider = "openai",
            LlmModel = "gpt",
            EnabledTools = new { Catalog = true },
            BusinessHours = new { },
            IsActive = false,
        };

        var response = await client.PostAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/bots",
            request,
            JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("único proveedor", body);
        Assert.Contains("gemini", body);
    }

    [Fact]
    public async Task GetBot_WithAnotherTenant_ReturnsNotFound()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.GetAsync($"/api/tenants/{OtherTenantId}/bots/{SandboxBotId}");

        // Antes: 404 por aislamiento RLS. Ahora el negocio ajeno se rechaza ya en la autorización (403).
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.DoesNotContain(SandboxBotId.ToString(), await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateBot_SecondActiveBotForChannel_ReturnsConflict()
    {
        using var client = factory.CreateAuthenticatedClient();

        var response = await client.PostAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/bots",
            ValidBotRequest(SandboxChannelId, isActive: true),
            JsonOptions);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        Assert.Contains("Ya existe un bot activo", body);
    }

    [Fact]
    public async Task CreateThenUpdateProduct_ValidData_ReturnsUpdatedProduct()
    {
        using var client = factory.CreateAuthenticatedClient();
        var sku = $"API-{Guid.NewGuid():N}";
        var productId = Guid.Empty;
        var createRequest = new
        {
            Sku = sku,
            Name = "Pan de prueba",
            Description = "Creado por la prueba de API.",
            PriceCents = 300,
            Currency = "USD",
            StockQuantity = 5,
            Attributes = new { Size = "medium" },
            IsActive = true,
        };

        try
        {
            var create = await client.PostAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/products",
                createRequest,
                JsonOptions);

            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            productId = created.RootElement.GetProperty("id").GetGuid();

            var updateRequest = new
            {
                Sku = sku,
                Name = "Pan actualizado",
                Description = "Actualizado por la prueba de API.",
                PriceCents = 450,
                Currency = "USD",
                StockQuantity = 8,
                Attributes = new { Size = "large" },
                IsActive = true,
            };

            var update = await client.PutAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/products/{productId}",
                updateRequest,
                JsonOptions);

            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            using var updated = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal("Pan actualizado", updated.RootElement.GetProperty("name").GetString());
            Assert.Equal(450, updated.RootElement.GetProperty("price_cents").GetInt32());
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
    public async Task CreateProduct_NameExceedsDatabaseLength_ReturnsBadRequestInSpanish()
    {
        using var client = factory.CreateAuthenticatedClient();
        var request = new
        {
            Sku = "TOO-LONG-NAME",
            Name = new string('n', 201),
            Description = (string?)null,
            PriceCents = 100,
            Currency = "USD",
            StockQuantity = 1,
            Attributes = new { },
            IsActive = true,
        };

        var response = await client.PostAsJsonAsync(
            $"/api/tenants/{SandboxTenantId}/products",
            request,
            JsonOptions);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("200 caracteres", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateAndConvertLegacyService_NormalizesInventoryAndPreservesTenantIsolation()
    {
        using var client = factory.CreateAuthenticatedClient();
        var productId = Guid.Empty;
        var sku = $"SERVICE-{Guid.NewGuid():N}";

        try
        {
            var legacyService = new
            {
                Sku = sku,
                Name = "Consulta inicial",
                Description = "Servicio sin inventario.",
                PriceCents = 2500,
                Currency = "USD",
                StockQuantity = 999,
                Attributes = new { item_type = "service", duration = "30 min" },
                IsActive = true,
            };
            var create = await client.PostAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/products", legacyService, JsonOptions);

            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using (var created = JsonDocument.Parse(await create.Content.ReadAsStringAsync()))
            {
                productId = created.RootElement.GetProperty("id").GetGuid();
                Assert.Equal("service", created.RootElement.GetProperty("item_type").GetString());
                Assert.Equal(0, created.RootElement.GetProperty("stock_quantity").GetInt32());
                Assert.Equal(
                    "service",
                    created.RootElement.GetProperty("attributes").GetProperty("item_type").GetString());
            }

            var otherTenant = await client.GetAsync($"/api/tenants/{OtherTenantId}/products");
            Assert.Equal(HttpStatusCode.Forbidden, otherTenant.StatusCode);
            Assert.DoesNotContain(productId.ToString(), await otherTenant.Content.ReadAsStringAsync());

            var crossTenantUpdate = await client.PutAsJsonAsync(
                $"/api/tenants/{OtherTenantId}/products/{productId}", legacyService, JsonOptions);
            Assert.Equal(HttpStatusCode.Forbidden, crossTenantUpdate.StatusCode);

            var physicalProduct = new
            {
                Sku = sku,
                Name = "Kit físico",
                Description = "Conversión a producto.",
                PriceCents = 3000,
                Currency = "USD",
                StockQuantity = 8,
                ItemType = "product",
                Attributes = new { item_type = "product", size = "medium" },
                IsActive = true,
            };
            var toProduct = await client.PutAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/products/{productId}", physicalProduct, JsonOptions);

            Assert.Equal(HttpStatusCode.OK, toProduct.StatusCode);
            using (var converted = JsonDocument.Parse(await toProduct.Content.ReadAsStringAsync()))
            {
                Assert.Equal("product", converted.RootElement.GetProperty("item_type").GetString());
                Assert.Equal(8, converted.RootElement.GetProperty("stock_quantity").GetInt32());
            }

            var fullFrontendServiceUpdate = new
            {
                Sku = sku,
                Name = "Consulta final",
                Description = "Conversión a servicio.",
                PriceCents = 3500,
                Currency = "USD",
                StockQuantity = 999,
                Attributes = new { item_type = "service", duration = "45 min" },
                IsActive = true,
            };
            var toService = await client.PutAsJsonAsync(
                $"/api/tenants/{SandboxTenantId}/products/{productId}", fullFrontendServiceUpdate, JsonOptions);

            Assert.Equal(HttpStatusCode.OK, toService.StatusCode);
            using var service = JsonDocument.Parse(await toService.Content.ReadAsStringAsync());
            Assert.Equal("service", service.RootElement.GetProperty("item_type").GetString());
            Assert.Equal(0, service.RootElement.GetProperty("stock_quantity").GetInt32());
        }
        finally
        {
            if (productId != Guid.Empty)
            {
                await factory.DeleteProductAsync(SandboxTenantId, productId);
            }
        }
    }

    private static object ValidBotRequest(Guid? channelId, bool isActive) => new
    {
        ChannelId = channelId,
        Name = "Bot API",
        SystemPrompt = "Ayuda al cliente con sus compras.",
        Tone = "friendly",
        LlmProvider = "gemini",
        LlmModel = "gemini-2.5-flash",
        EnabledTools = new { Catalog = true, Leads = true, Faq = true, Handoff = true },
        BusinessHours = new { },
        IsActive = isActive,
    };
}
