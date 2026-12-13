namespace Akryonix.BotIa.Infrastructure.Llm;

/// <summary>ConfiguraciÃ³n no persistida del acceso a Gemini.</summary>
public sealed class GeminiOptions
{
    /// <summary>API key cargada desde user-secrets o variables de entorno.</summary>
    public string ApiKey { get; init; } = string.Empty;
}
