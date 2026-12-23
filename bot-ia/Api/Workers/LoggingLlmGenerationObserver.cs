using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Api.Workers;

/// <summary>
/// Registra eventos diagnósticos de generación con IA. Solo escribe campos seguros del evento
/// (tipo, intento, modelo, categoría de fallo y duración): nunca mensajes, prompts ni cargas.
/// </summary>
public sealed partial class LoggingLlmGenerationObserver(ILogger<LoggingLlmGenerationObserver> logger)
    : ILlmGenerationObserver
{
    public void Observe(LlmGenerationEvent generationEvent)
    {
        ArgumentNullException.ThrowIfNull(generationEvent);
        LogEvent(
            logger,
            generationEvent.CorrelationId,
            generationEvent.EventType,
            generationEvent.Attempt,
            generationEvent.Model,
            generationEvent.FailureCategory,
            generationEvent.DurationMilliseconds);
    }

    [LoggerMessage(
        Level = LogLevel.Information,
        Message = "Generación IA {EventType} (correlación {CorrelationId}, intento {Attempt}, modelo {Model}, fallo {FailureCategory}, {DurationMilliseconds} ms).")]
    private static partial void LogEvent(
        ILogger logger,
        string correlationId,
        string eventType,
        string? attempt,
        string? model,
        string? failureCategory,
        long durationMilliseconds);
}
