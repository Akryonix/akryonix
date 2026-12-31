using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

namespace Akryonix.BotIa.Api.Workers;

/// <summary>
/// Un ciclo del worker secuencial de Telegram: recuperación periódica acotada a los tenants piloto y
/// procesamiento de, como máximo, un job de los tres tipos con implementación real.
/// <para>
/// Cada ciclo abre su propio alcance de DI (repositorios, proveedor LLM y cliente HTTP con la vida útil
/// correcta). El procesador se crea con el filtro explícito, de modo que ningún otro tipo, tenant o producto
/// puede reclamarse, y sin handlers falsos. Los fallos de recuperación se registran sin datos y nunca impiden
/// procesar; los fallos de la cola se propagan para que el bucle espere un retardo acotado.
/// </para>
/// </summary>
public sealed class TelegramWorkerCycle(
    IServiceScopeFactory scopeFactory,
    NpgsqlDataSource dataSource,
    TelegramWorkerSettings settings,
    TelegramOutboundDeliveryReconciler reconciler,
    ITelegramBotTokenResolver tokenResolver,
    ILlmGenerationObserver generationObserver,
    TimeProvider timeProvider,
    ILogger<TelegramWorkerCycle> logger)
{
    private readonly PostgresJobQueue queue = new(dataSource);
    private long? nextRecoveryTimestamp;

    /// <summary>Recupera si corresponde y procesa como máximo un job.</summary>
    public async Task<JobProcessingOutcome> RunAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await RecoverIfDueAsync(cancellationToken);

        await using var scope = scopeFactory.CreateAsyncScope();
        var processor = CreateProcessor(scope.ServiceProvider);
        return await processor.ProcessNextAsync(cancellationToken);
    }

    /// <summary>
    /// Recupera jobs trabados y concilia entregas de cada tenant piloto. Se omite hasta que pase el intervalo,
    /// que se reprograma aunque haya fallos para no girar en vacío.
    /// </summary>
    internal async Task RecoverIfDueAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetTimestamp();
        if (nextRecoveryTimestamp is { } due && now < due)
        {
            return;
        }

        nextRecoveryTimestamp = now + (long)(settings.RecoveryInterval.TotalSeconds * timeProvider.TimestampFrequency);

        var filter = settings.ClaimFilter!;
        foreach (var tenantId in filter.TenantIds)
        {
            try
            {
                var instant = timeProvider.GetUtcNow();
                var recovered = await queue.RecoverStaleJobsAsync(
                    tenantId,
                    filter.Types.ToArray(),
                    instant - settings.StaleThreshold,
                    instant + TelegramWorkerSettings.RecoveryRetryDelay,
                    cancellationToken);
                var reconciled = await reconciler.ReconcileAsync(tenantId, timeProvider.GetUtcNow(), cancellationToken);

                if (recovered > 0 || reconciled.Total > 0)
                {
                    logger.LogInformation(
                        "Recuperación del tenant {TenantId}: {Recovered} jobs, {Uncertain} entregas inciertas, {Failed} entregas fallidas.",
                        tenantId,
                        recovered,
                        reconciled.UncertainCount,
                        reconciled.FailedCount);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                // Solo el tipo de excepción: el mensaje podría contener datos de conexión.
                logger.LogWarning(
                    "Falló la recuperación del tenant {TenantId} ({ExceptionType}).",
                    tenantId,
                    exception.GetType().Name);
            }
        }
    }

    private JobProcessor CreateProcessor(IServiceProvider services)
    {
        var generator = new BotReplyGenerator(
            services.GetRequiredService<IProductCatalogReader>(),
            services.GetRequiredService<ILlmProvider>(),
            settings.FallbackModel,
            settings.Generation,
            generationObserver,
            timeProvider);
        var composer = new BotReplyComposer(generator, generationObserver);

        IJobHandler[] handlers =
        [
            new TelegramWebhookEventJobHandler(dataSource, timeProvider),
            new TelegramInboundMessageJobHandler(
                dataSource,
                services.GetRequiredService<IBotConfigRepository>(),
                new PostgresMessageRepository(dataSource),
                composer,
                timeProvider,
                adminAllowlist: new Akryonix.BotIa.Core.Commands.TelegramAdminAllowlist(settings.Admins)),
            new TelegramOutboundMessageJobHandler(
                dataSource,
                tokenResolver,
                services.GetRequiredService<ITelegramOutboundTransport>(),
                timeProvider),
        ];

        return new JobProcessor(queue, handlers, settings.ClaimFilter!);
    }
}
