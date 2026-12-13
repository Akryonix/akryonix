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
                "Gemini:ApiKey no estÃ¡ configurada mediante user-secrets o variables de entorno.");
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
                $"Gemini devolviÃ³ HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }

        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
            return ParseResponse(document.RootElement);
        }
        catch (JsonException exception)
        {
            throw new LlmProviderException("Gemini devolviÃ³ una respuesta JSON invÃ¡lida.", exception);
        }
    }

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private static LlmResponse ParseResponse(JsonElement root)
    {
        if (!root.TryGetProperty("candidates", out var candidates) || candidates.GetArrayLength() == 0)
        {
            throw new LlmProviderException("Gemini no devolviÃ³ candidatos de respuesta.");
        }

        var content = candidates[0].GetProperty("content");
        var texts = content.GetProperty("parts")
            .EnumerateArray()
            .Where(part => part.TryGetProperty("text", out _))
            .Select(part => part.GetProperty("text").GetString())
            .Where(text => !string.IsNullOrEmpty(text));
        var text = string.Concat(texts);

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new LlmProviderException("Gemini no devolviÃ³ texto en el primer candidato.");
        }

        if (!root.TryGetProperty("usageMetadata", out var usage) ||
            !usage.TryGetProperty("promptTokenCount", out var inputTokens) ||
            !usage.TryGetProperty("candidatesTokenCount", out var outputTokens))
        {
            throw new LlmProviderException("Gemini no devolviÃ³ el consumo real de tokens.");
        }

        return new LlmResponse(text, inputTokens.GetInt32(), outputTokens.GetInt32());
    }
}
