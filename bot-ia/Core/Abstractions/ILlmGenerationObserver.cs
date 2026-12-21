namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Recibe eventos diagnósticos seguros del proceso de generación con IA.</summary>
public interface ILlmGenerationObserver
{
    /// <summary>Registra un evento que no contiene mensajes, prompts ni cargas del proveedor.</summary>
    void Observe(LlmGenerationEvent generationEvent);
}
