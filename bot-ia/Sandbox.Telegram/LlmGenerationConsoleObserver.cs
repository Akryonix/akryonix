using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Sandbox.Telegram;

/// <summary>Escribe en consola eventos JSON sanitizados de generación con IA.</summary>
public sealed class LlmGenerationConsoleObserver : ILlmGenerationObserver
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    /// <inheritdoc />
    public void Observe(LlmGenerationEvent generationEvent) =>
        Console.WriteLine(JsonSerializer.Serialize(generationEvent, JsonOptions));
}
