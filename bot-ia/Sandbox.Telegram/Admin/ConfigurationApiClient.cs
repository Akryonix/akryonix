using System.Net.Http.Json;
using System.Text.Json;
using Akryonix.BotIa.Sandbox.Telegram.Configuration;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Cliente HTTP del mismo contrato que usará el panel web.</summary>
public sealed class ConfigurationApiClient(HttpClient httpClient, SandboxApiOptions options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <summary>Lee el bot fijo del sandbox.</summary>
    public async Task<BotApiModel> GetBotAsync(CancellationToken cancellationToken)
    {
        using var request = Request(
            HttpMethod.Get,
            $"/api/tenants/{options.TenantId}/bots/{options.BotId}");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return (await response.Content.ReadFromJsonAsync<BotApiModel>(JsonOptions, cancellationToken))!;
    }

    /// <summary>Lista los productos del sandbox.</summary>
    public async Task<IReadOnlyList<ProductApiModel>> GetProductsAsync(CancellationToken cancellationToken)
    {
        using var request = Request(HttpMethod.Get, $"/api/tenants/{options.TenantId}/products");
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadFromJsonAsync<List<ProductApiModel>>(JsonOptions, cancellationToken) ?? [];
    }

    /// <summary>Aplica por HTTP el plan previamente validado.</summary>
    public async Task ApplyAsync(ConfigurationChangePlan plan, CancellationToken cancellationToken)
    {
        if (plan.Bot is not null)
        {
            await SendJsonAsync(
                HttpMethod.Put,
                $"/api/tenants/{options.TenantId}/bots/{options.BotId}",
                plan.Bot,
                cancellationToken);
        }

        var currentProducts = await GetProductsAsync(cancellationToken);
        foreach (var product in plan.Products)
        {
            var existing = currentProducts.FirstOrDefault(item =>
                string.Equals(item.Sku, product.Sku, StringComparison.OrdinalIgnoreCase));
            var path = existing is null
                ? $"/api/tenants/{options.TenantId}/products"
                : $"/api/tenants/{options.TenantId}/products/{existing.Id}";
            await SendJsonAsync(existing is null ? HttpMethod.Post : HttpMethod.Put, path, product, cancellationToken);
        }
    }

    private async Task SendJsonAsync<T>(
        HttpMethod method,
        string path,
        T body,
        CancellationToken cancellationToken)
    {
        using var request = Request(method, path);
        request.Content = JsonContent.Create(body, options: JsonOptions);
        using var response = await httpClient.SendAsync(request, cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
    }

    private HttpRequestMessage Request(HttpMethod method, string path)
    {
        var request = new HttpRequestMessage(method, new Uri(options.BaseUrl, path));
        request.Headers.Add("X-Api-Key", options.ApiKey);
        return request;
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var detail = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new InvalidOperationException(
            $"La API devolvió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}): {detail}");
    }
}
