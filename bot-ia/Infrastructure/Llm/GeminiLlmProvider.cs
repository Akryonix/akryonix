using System.Net.Http.Json;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Infrastructure.Llm;

/// <summary>Proveedor Gemini mediante la API REST <c>generateContent</c>.</summary>
public sealed class GeminiLlmProvider(HttpClient httpClient, GeminiOptions options) : ILlmProvider
{
    public const string BaseAddress = "https://generativelanguage.googleapis.com/";

    /// <summary>Genera texto y devuelve los tokens informados por Gemini.</summary>
    public async Task<LlmResponse> GenerateAsync(
        LlmRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (!string.Equals(request.Provider, "gemini", StringComparison.OrdinalIgnoreCase))
        {
            throw new LlmProviderException($"El proveedor '{request.Provider}' no es compatible con Gemini.");
        }

        if (string.IsNullOrWhiteSpace(options.ApiKey))
        {
            throw new LlmProviderException(
                "Gemini:ApiKey no está configurada mediante user-secrets o variables de entorno.");
        }

        var body = new
        {
            SystemInstruction = new
            {
                Parts = new[]
                {
                    new { Text = $"{request.SystemPrompt}\n\nTono solicitado: {request.Tone}." },
                },
            },
            Contents = new[]
            {
                new
                {
                    Role = "user",
                    Parts = new[] { new { Text = request.UserMessage } },
                },
            },
        };

        var model = Uri.EscapeDataString(request.Model);
        using var httpRequest = new HttpRequestMessage(
            HttpMethod.Post,
            $"v1beta/models/{model}:generateContent")
        {
            Content = JsonContent.Create(body, options: JsonOptions),
        };
        httpRequest.Headers.Add("x-goog-api-key", options.ApiKey);

        using var response = await httpClient.SendAsync(httpRequest, cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            throw new LlmProviderException(
                $"Gemini devolvió HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParseResponse(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new LlmProviderException("Gemini devolvió una respuesta JSON inválida.", exception);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static LlmResponse ParseResponse(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) ||
            candidates.ValueKind != JsonValueKind.Array ||
            candidates.GetArrayLength() == 0)
        {
            throw new LlmProviderException("Gemini no devolvió candidatos de respuesta.");
        }

        var candidate = candidates[0];
        if (candidate.ValueKind != JsonValueKind.Object ||
            !candidate.TryGetProperty("content", out var content) ||
            content.ValueKind != JsonValueKind.Object ||
            !content.TryGetProperty("parts", out var parts) ||
            parts.ValueKind != JsonValueKind.Array ||
            parts.GetArrayLength() == 0)
        {
            var finishReason = candidate.ValueKind == JsonValueKind.Object &&
                               candidate.TryGetProperty("finishReason", out var reason)
                ? reason.GetString()
                : null;
            var reasonDetail = string.IsNullOrWhiteSpace(finishReason)
                ? string.Empty
                : $" Motivo informado: {finishReason}.";
            throw new LlmProviderException(
                $"Gemini no devolvió content.parts; la respuesta pudo ser bloqueada.{reasonDetail}");
        }

        var texts = parts
            .EnumerateArray()
            .Where(part => part.TryGetProperty("text", out _))
            .Select(part => part.GetProperty("text").GetString())
            .Where(text => !string.IsNullOrEmpty(text));
        var text = string.Concat(texts);

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new LlmProviderException("Gemini no devolvió texto en el primer candidato.");
        }

        if (!root.TryGetProperty("usageMetadata", out var usage) ||
            !usage.TryGetProperty("promptTokenCount", out var inputTokens) ||
            !usage.TryGetProperty("candidatesTokenCount", out var outputTokens))
        {
            throw new LlmProviderException("Gemini no devolvió el consumo real de tokens.");
        }

        return new LlmResponse(text, inputTokens.GetInt32(), outputTokens.GetInt32());
    }
}
