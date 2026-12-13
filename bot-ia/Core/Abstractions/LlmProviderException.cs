namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Indica que el proveedor LLM no pudo generar una respuesta válida.</summary>
public sealed class LlmProviderException(string message, Exception? innerException = null) :
    Exception(message, innerException);
