namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Resultado inmutable y validado devuelto por un handler.</summary>
public sealed record JobExecutionResult
{
    private JobExecutionResult(JobExecutionOutcome outcome, DateTimeOffset? retryAt)
    {
        Outcome = outcome;
        RetryAt = retryAt;
    }

    public JobExecutionOutcome Outcome { get; }

    /// <summary>Instante explícito de reintento; solo existe para <see cref="JobExecutionOutcome.RetryRequested"/>.</summary>
    public DateTimeOffset? RetryAt { get; }

    /// <summary>Indica que el job terminó correctamente.</summary>
    public static JobExecutionResult Completed() => new(JobExecutionOutcome.Completed, null);

    /// <summary>Solicita que la cola reprograme el job en el instante indicado.</summary>
    public static JobExecutionResult Retry(DateTimeOffset retryAt) =>
        new(JobExecutionOutcome.RetryRequested, retryAt);

    /// <summary>Indica que el job falló definitivamente.</summary>
    public static JobExecutionResult TerminalFailure() => new(JobExecutionOutcome.TerminalFailure, null);
}
