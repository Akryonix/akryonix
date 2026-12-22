namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Decisiones que un handler puede tomar después de ejecutar un job.</summary>
public enum JobExecutionOutcome
{
    Completed,
    RetryRequested,
    TerminalFailure,
}
