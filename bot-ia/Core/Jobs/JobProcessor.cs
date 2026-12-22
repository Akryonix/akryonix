using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Reclama y ejecuta un job por ciclo, sin imponer políticas de reintento.</summary>
public sealed class JobProcessor
{
    private readonly IJobQueue queue;
    private readonly IReadOnlyDictionary<JobType, IJobHandler> handlers;

    /// <summary>
    /// Crea el procesador y exige exactamente un handler para cada <see cref="JobType"/> conocido.
    /// </summary>
    public JobProcessor(IJobQueue queue, IEnumerable<IJobHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(queue);
        ArgumentNullException.ThrowIfNull(handlers);

        var registered = handlers.ToArray();
        if (registered.Any(handler => handler is null))
        {
            throw new ArgumentException("Los handlers registrados no pueden contener valores nulos.", nameof(handlers));
        }

        var invalid = registered.FirstOrDefault(handler => !Enum.IsDefined(handler.SupportedType));
        if (invalid is not null)
        {
            throw new ArgumentException("Hay un handler con un tipo de job no válido.", nameof(handlers));
        }

        var duplicate = registered
            .GroupBy(handler => handler.SupportedType)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            throw new ArgumentException($"Hay más de un handler para {duplicate.Key}.", nameof(handlers));
        }

        var byType = registered.ToDictionary(handler => handler.SupportedType);
        var missing = Enum.GetValues<JobType>().Where(type => !byType.ContainsKey(type)).ToArray();
        if (missing.Length > 0)
        {
            throw new ArgumentException(
                $"Faltan handlers para: {string.Join(", ", missing)}.",
                nameof(handlers));
        }

        this.queue = queue;
        this.handlers = byType;
    }

    /// <summary>Procesa como máximo un job disponible.</summary>
    public async Task<JobProcessingOutcome> ProcessNextAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var job = await queue.ClaimNextAsync(cancellationToken);
        if (job is null)
        {
            return JobProcessingOutcome.Idle;
        }

        JobExecutionResult execution;
        try
        {
            execution = await handlers[job.Type].ExecuteAsync(job, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            if (execution is null)
            {
                return JobProcessingOutcome.Unresolved;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return JobProcessingOutcome.Unresolved;
        }

        return execution.Outcome switch
        {
            JobExecutionOutcome.Completed =>
                await TransitionAsync(queue.CompleteAsync(job, cancellationToken), JobProcessingOutcome.Completed),
            JobExecutionOutcome.RetryRequested =>
                await TransitionAsync(
                    queue.FailAsync(job, execution.RetryAt!.Value, cancellationToken),
                    job.Attempt >= job.MaxAttempts
                        ? JobProcessingOutcome.TerminalFailure
                        : JobProcessingOutcome.RetryScheduled),
            JobExecutionOutcome.TerminalFailure =>
                await TransitionAsync(
                    queue.FailAsync(job, retryAt: null, cancellationToken),
                    JobProcessingOutcome.TerminalFailure),
            _ => JobProcessingOutcome.Unresolved,
        };
    }

    private static async Task<JobProcessingOutcome> TransitionAsync(
        Task<bool> transition,
        JobProcessingOutcome successOutcome) =>
        await transition ? successOutcome : JobProcessingOutcome.LostClaim;
}
