using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Ejecuta un tipo concreto de job ya reclamado.</summary>
public interface IJobHandler
{
    /// <summary>Tipo de job que este handler puede ejecutar.</summary>
    JobType SupportedType { get; }

    /// <summary>Ejecuta el job y devuelve una decisión explícita de persistencia.</summary>
    Task<JobExecutionResult> ExecuteAsync(ClaimedJob job, CancellationToken cancellationToken);
}
