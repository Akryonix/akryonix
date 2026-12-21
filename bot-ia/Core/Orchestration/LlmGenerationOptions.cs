namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Configura los límites temporales de una generación de respuesta con IA.</summary>
public sealed record LlmGenerationOptions
{
    /// <summary>Timeout por intento usado cuando la configuración no especifica uno.</summary>
    public const int DefaultAttemptTimeoutSeconds = 15;

    /// <summary>Presupuesto total usado cuando la configuración no especifica uno.</summary>
    public const int DefaultGenerationBudgetSeconds = 25;

    private static readonly TimeSpan MaximumAttemptTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan MaximumGenerationBudget = TimeSpan.FromMinutes(10);

    private LlmGenerationOptions(TimeSpan attemptTimeout, TimeSpan generationBudget)
    {
        AttemptTimeout = attemptTimeout;
        GenerationBudget = generationBudget;
    }

    /// <summary>Tiempo máximo permitido para cada invocación individual.</summary>
    public TimeSpan AttemptTimeout { get; }

    /// <summary>Tiempo máximo acumulado para la generación primaria y alternativa.</summary>
    public TimeSpan GenerationBudget { get; }

    /// <summary>Crea opciones a partir de valores de configuración expresados en segundos.</summary>
    public static LlmGenerationOptions Create(
        int attemptTimeoutSeconds = DefaultAttemptTimeoutSeconds,
        int generationBudgetSeconds = DefaultGenerationBudgetSeconds) =>
        Create(TimeSpan.FromSeconds(attemptTimeoutSeconds), TimeSpan.FromSeconds(generationBudgetSeconds));

    /// <summary>Crea opciones usando duraciones explícitas, útil para pruebas controladas.</summary>
    public static LlmGenerationOptions Create(TimeSpan attemptTimeout, TimeSpan generationBudget)
    {
        if (attemptTimeout <= TimeSpan.Zero || attemptTimeout > MaximumAttemptTimeout)
        {
            throw new ArgumentOutOfRangeException(
                nameof(attemptTimeout),
                $"El timeout por intento debe ser mayor que cero y no superar {MaximumAttemptTimeout.TotalSeconds:0} segundos.");
        }

        if (generationBudget <= TimeSpan.Zero || generationBudget > MaximumGenerationBudget)
        {
            throw new ArgumentOutOfRangeException(
                nameof(generationBudget),
                $"El presupuesto de generación debe ser mayor que cero y no superar {MaximumGenerationBudget.TotalSeconds:0} segundos.");
        }

        if (attemptTimeout > generationBudget)
        {
            throw new ArgumentException(
                "El timeout por intento no puede superar el presupuesto total de generación.",
                nameof(attemptTimeout));
        }

        return new LlmGenerationOptions(attemptTimeout, generationBudget);
    }
}
