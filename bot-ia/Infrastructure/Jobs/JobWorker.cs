using Akryonix.BotIa.Core.Jobs;

namespace Akryonix.BotIa.Infrastructure.Jobs;

/// <summary>
/// Bucle cooperativo que procesa jobs de uno en uno y espera cuando no hay trabajo o un claim queda sin resolver.
/// No se registra ni inicia automáticamente: lo hospeda el llamador (ver el worker de Telegram de la API).
/// </summary>
public sealed class JobWorker
{
    private readonly Func<CancellationToken, Task<JobProcessingOutcome>> cycle;
    private readonly TimeSpan pollingDelay;
    private readonly TimeSpan? failureDelay;
    private readonly Func<TimeSpan, CancellationToken, Task> delayAsync;
    private readonly Action<Exception>? onCycleFailure;

    /// <summary>Crea un worker con una espera positiva y explícita entre ciclos sin progreso.</summary>
    /// <param name="processor">Procesador de un job por ciclo.</param>
    /// <param name="pollingDelay">Espera aplicada cuando no hay job o la ejecución queda sin resolver.</param>
    /// <param name="delayAsync">Espera sustituible para pruebas; por defecto usa <see cref="Task.Delay(TimeSpan, CancellationToken)"/>.</param>
    public JobWorker(
        JobProcessor processor,
        TimeSpan pollingDelay,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null)
        : this(CycleOf(processor), pollingDelay, failureDelay: null, delayAsync, onCycleFailure: null)
    {
    }

    /// <summary>
    /// Crea un worker sobre un ciclo arbitrario (por ejemplo, uno con alcance de DI propio). Con
    /// <paramref name="failureDelay"/> una excepción del ciclo no detiene el bucle: se notifica a
    /// <paramref name="onCycleFailure"/> y se espera esa duración acotada antes de reintentar, sin girar
    /// en vacío. Sin <paramref name="failureDelay"/> las excepciones se propagan como en el constructor básico.
    /// La cancelación siempre se propaga.
    /// </summary>
    public JobWorker(
        Func<CancellationToken, Task<JobProcessingOutcome>> cycle,
        TimeSpan pollingDelay,
        TimeSpan? failureDelay,
        Func<TimeSpan, CancellationToken, Task>? delayAsync = null,
        Action<Exception>? onCycleFailure = null)
    {
        ArgumentNullException.ThrowIfNull(cycle);
        if (pollingDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(pollingDelay), "La espera de polling debe ser positiva.");
        }

        if (failureDelay is { } failure && failure <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(failureDelay), "La espera tras un fallo debe ser positiva.");
        }

        this.cycle = cycle;
        this.pollingDelay = pollingDelay;
        this.failureDelay = failureDelay;
        this.delayAsync = delayAsync ?? Task.Delay;
        this.onCycleFailure = onCycleFailure;
    }

    /// <summary>Ejecuta ciclos hasta que el llamador solicita la cancelación.</summary>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            JobProcessingOutcome outcome;
            try
            {
                outcome = await cycle(cancellationToken);
            }
            catch (Exception exception) when (
                failureDelay is not null &&
                !cancellationToken.IsCancellationRequested &&
                exception is not OperationCanceledException)
            {
                NotifyFailure(exception);
                await delayAsync(failureDelay.Value, cancellationToken);
                continue;
            }

            if (outcome is JobProcessingOutcome.Idle or JobProcessingOutcome.Unresolved)
            {
                await delayAsync(pollingDelay, cancellationToken);
            }
        }
    }

    private static Func<CancellationToken, Task<JobProcessingOutcome>> CycleOf(JobProcessor processor)
    {
        ArgumentNullException.ThrowIfNull(processor);
        return processor.ProcessNextAsync;
    }

    private void NotifyFailure(Exception exception)
    {
        try
        {
            onCycleFailure?.Invoke(exception);
        }
        catch (Exception)
        {
            // El observador nunca debe romper el bucle.
        }
    }
}
