namespace Akryonix.BotIa.Api.Services;

/// <summary>Indica que el proveedor LLM aÃºn no estÃ¡ disponible.</summary>
public sealed class LlmProviderUnavailableException(string message) : Exception(message);
