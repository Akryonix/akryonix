using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Infrastructure.Jobs;

/// <summary>
/// Bucle cooperativo que procesa jobs de uno en uno y espera cuando no hay trabajo o un claim queda sin resolver.
/// No se registra ni inicia automáticamente.
/// </summary>
public sealed class JobWorker
{
    private readonly JobProcessor processor;
    private readonly TimeSpan pollingDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;

    /// <summary>Crea un worker con una espera positiva y explícita entre ciclos sin progreso.</summary>
    /// <param name="processor">Procesador de un job por ciclo.</param>
    /// <param name="pollingDelay">Espera aplicada cuando no hay job o la ejecución queda sin resolver.</param>
    /// <param name="delayAsync">Espera sustituible para pruebas; por defecto usa <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public JobWorker(
        JobProcessor processor,
        TimeSpan pollingDelay,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
    {
        ArgumentNullException.ThrowIfNull(processor);
        if (pollingDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollingDelay), "La espera de polling debe ser positiva.");
        }

        this.processor = processor;
        this.pollingDelay = pollingDelay;
        this.delayAsync = delayAsync ?? Task.Delay;
    }

    /// <summary>Ejecuta ciclos hasta que el llamador solicita la cancelación.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var outcome = await processor.ProcessNextAsync(cancellationToken);

            if (outcome is JobProcessingOutcome.Idle or JobProcessingOutcome.Unresolved)
            {
                await delayAsync(pollingDelay, cancellationToken);
            }
        }
    }
}
