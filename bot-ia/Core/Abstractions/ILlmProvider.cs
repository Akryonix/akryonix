namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Proveedor de modelos de IA (Gemini en el piloto). Cada proveedor es una implementación
/// distinta en Infrastructure; Core no conoce ninguno en particular.
/// </summary>
public interface ILlmProvider
{
    /// <summary>Genera la respuesta del bot al mensaje del cliente.</summary>
    Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken);
}
