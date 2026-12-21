namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Evento diagnóstico estructurado y sanitizado de una generación con IA.
/// </summary>
/// <param name="CorrelationId">Identificador opaco de la generación.</param>
/// <param name="EventType">Tipo controlado de evento.</param>
/// <param name="Attempt">Intento primario o alternativo, cuando aplica.</param>
/// <param name="Model">Modelo invocado o que produjo la respuesta, cuando aplica.</param>
/// <param name="FailureCategory">Categoría segura del fallo, sin mensajes arbitrarios.</param>
/// <param name="DurationMilliseconds">Duración monotónica observada.</param>
public sealed record LlmGenerationEvent(
    string CorrelationId,
    string EventType,
    string? Attempt,
    string? Model,
    string? FailureCategory,
    long DurationMilliseconds);
