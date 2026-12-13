namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Indica que el proveedor LLM no pudo generar una respuesta vÃ¡lida.</summary>
public sealed class LlmProviderException(string message, Exception? innerException = null) :
    Exception(message, innerException);
