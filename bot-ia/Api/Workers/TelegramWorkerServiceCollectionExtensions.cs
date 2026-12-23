using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Telegram;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

namespace Akryonix.BotIa.Api.Workers;

/// <summary>
/// Registro del worker de Telegram. La configuración se lee y valida al resolver
/// <see cref="TelegramWorkerSettings"/> (al iniciar el host), cuando ya incluye todas las fuentes
/// (appsettings, user-secrets, variables de entorno). Sin <c>Telegram:Worker:Enabled=true</c> el servicio
/// hospedado es inerte: no abre conexiones, no reclama jobs y no valida nada más. Habilitado e inválido,
/// el host no arranca (falla cerrado).
/// </summary>
public static class TelegramWorkerServiceCollectionExtensions
{
    public static IServiceCollection AddTelegramWorker(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.AddSingleton(serviceProvider =>
            TelegramWorkerSettings.Load(serviceProvider.GetRequiredService<IConfiguration>()));
        services.AddSingleton<ILlmGenerationObserver, LoggingLlmGenerationObserver>();
        services.AddSingleton<TelegramOutboundDeliveryReconciler>(serviceProvider =>
            new TelegramOutboundDeliveryReconciler(serviceProvider.GetRequiredService<NpgsqlDataSource>()));

        // Cliente de Telegram: timeout acotado, sin redirecciones, sin reintentos automáticos (no hay
        // controladores de resiliencia) y sin registrar URLs, que contienen el token.
        services.AddHttpClient<ITelegramOutboundTransport, TelegramOutboundTransport>()
            .ConfigureHttpClient((serviceProvider, client) =>
                client.Timeout = serviceProvider.GetRequiredService<TelegramWorkerSettings>().TelegramHttpTimeout)
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                UseCookies = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            })
            .RemoveAllLoggers();

        services.AddSingleton<IHostedService>(serviceProvider =>
        {
            var settings = serviceProvider.GetRequiredService<TelegramWorkerSettings>();
            if (!settings.Enabled)
            {
                return new DisabledTelegramWorker();
            }

            var timeProvider = serviceProvider.GetService<TimeProvider>() ?? TimeProvider.System;
            var cycle = new TelegramWorkerCycle(
                serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                serviceProvider.GetRequiredService<NpgsqlDataSource>(),
                settings,
                serviceProvider.GetRequiredService<TelegramOutboundDeliveryReconciler>(),
                new ConfiguredTelegramBotTokenResolver(settings.Credentials),
                serviceProvider.GetRequiredService<ILlmGenerationObserver>(),
                timeProvider,
                serviceProvider.GetRequiredService<ILogger<TelegramWorkerCycle>>());
            return new TelegramWorkerHostedService(
                cycle, settings, serviceProvider.GetRequiredService<ILogger<TelegramWorkerHostedService>>());
        });

        return services;
    }
}

/// <summary>Servicio hospedado inerte cuando el worker no está habilitado.</summary>
internal sealed class DisabledTelegramWorker : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
