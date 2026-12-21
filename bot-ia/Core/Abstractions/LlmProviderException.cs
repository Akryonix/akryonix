namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Indica que el proveedor LLM no pudo generar una respuesta válida.</summary>
public sealed class LlmProviderException(string message, Exception? innerException = null) :
    Exception(message, innerException)
{
    /// <summary>
    /// Indica que el fallo es temporal (servicio no disponible, límite de uso, error de transporte o
    /// tiempo agotado) y que tiene sentido intentar con otro modelo. Por defecto es <c>false</c>.
    /// </summary>
    public bool IsTransient { get; init; }
}
