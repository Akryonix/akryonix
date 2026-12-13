using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Api.Services;

/// <summary>Marcador temporal hasta registrar Gemini en el Paso 3.</summary>
public sealed class UnavailableLlmProvider : ILlmProvider
{
    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken) =>
        throw new LlmProviderUnavailableException(
            "El proveedor LLM todavÃ­a no estÃ¡ configurado. Complete la configuraciÃ³n de Gemini.");
}
