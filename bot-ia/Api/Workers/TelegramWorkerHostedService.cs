using Akryonix.BotIa.Infrastructure.Jobs;

namespace Akryonix.BotIa.Api.Workers;

/// <summary>
/// Hospeda el <see cref="JobWorker"/> secuencial de Telegram: un solo bucle, espera de polling positiva,
/// retardo acotado tras fallos transitorios de la cola y cierre cooperativo al detener el host. Una
/// reclamación en curso al apagar queda en <c>processing</c> y se recupera por antigüedad.
/// </summary>
public sealed partial class TelegramWorkerHostedService(
    TelegramWorkerCycle cycle,
    TelegramWorkerSettings settings,
    ILogger<TelegramWorkerHostedService> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        // Libera el hilo de arranque del host antes del primer acceso a la base.
        await Task.Yield();

        var worker = new JobWorker(
            cycle.RunAsync,
            settings.PollingDelay,
            settings.FailureDelay,
            onCycleFailure: exception => LogCycleFailure(logger, exception.GetType().Name, settings.FailureDelay.TotalMilliseconds));

        LogStarted(logger, settings.ClaimFilter!.TenantIds.Count);
        try
        {
            await worker.RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Cierre cooperativo.
        }

        LogStopped(logger);
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker de Telegram iniciado para {TenantCount} tenants piloto.")]
    private static partial void LogStarted(ILogger logger, int tenantCount);

    [LoggerMessage(Level = LogLevel.Information, Message = "Worker de Telegram detenido.")]
    private static partial void LogStopped(ILogger logger);

    [LoggerMessage(
        Level = LogLevel.Warning,
        Message = "Falló un ciclo del worker de Telegram ({ExceptionType}); se reintenta tras {DelayMilliseconds} ms.")]
    private static partial void LogCycleFailure(ILogger logger, string exceptionType, double delayMilliseconds);
}
