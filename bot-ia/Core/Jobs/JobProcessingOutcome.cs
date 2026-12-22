namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Resultado observable de un ciclo del procesador, sin datos sensibles del job.</summary>
public enum JobProcessingOutcome
{
    Idle,
    Completed,
    RetryScheduled,
    TerminalFailure,
    LostClaim,
    Unresolved,
}
