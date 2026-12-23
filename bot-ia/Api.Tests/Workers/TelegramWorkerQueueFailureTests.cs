using Akryonix.BotIa.Api.Workers;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Catalog;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.Telegram;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Akryonix.BotIa.Api.Tests.Workers;

/// <summary>El worker no entra en un bucle sin control cuando la cola de PostgreSQL no responde.</summary>
public class TelegramWorkerQueueFailureTests
{
    private static readonly Guid Tenant = Guid.Parse("00000000-0000-4000-a000-0000000000a1");
    private const string Token = "1234567:AAAsecreto_de-prueba";

    [Fact]
    public async Task HostedService_QueueUnavailable_RetriesWithBoundedDelayAndStopsGracefully()
    {
        // Credenciales rechazadas por el servidor local: toda conexión falla de inmediato.
        await using var dataSource = NpgsqlDataSource.Create(
            "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=contrasena-incorrecta;Timeout=2;Pooling=false");
        var failureDelay = TimeSpan.FromMilliseconds(250);
        var settings = new TelegramWorkerSettings
        {
            Enabled = true,
            PollingDelay = TimeSpan.FromMilliseconds(50),
            FailureDelay = failureDelay,
            RecoveryInterval = TimeSpan.FromMilliseconds(250),
            Generation = LlmGenerationOptions.Create(),
            ClaimFilter = JobClaimFilter.Create(TelegramWorkerSettings.SupportedJobTypes, [Tenant]),
            Credentials = [new TelegramBotBinding(Tenant, Guid.NewGuid(), "cuentaA", Token)],
        };
        var services = new ServiceCollection();
        services.AddSingleton<IProductCatalogReader, EmptyCatalog>();
        services.AddSingleton<IBotConfigRepository, EmptyBots>();
        services.AddSingleton<ILlmProvider, NoLlm>();
        services.AddSingleton<ITelegramOutboundTransport, NoTransport>();
        await using var provider = services.BuildServiceProvider();
        var logger = new CountingLogger<TelegramWorkerHostedService>();
        var cycle = new TelegramWorkerCycle(
            provider.GetRequiredService<IServiceScopeFactory>(),
            dataSource,
            settings,
            new TelegramOutboundDeliveryReconciler(dataSource),
            new ConfiguredTelegramBotTokenResolver(settings.Credentials),
            new NullObserver(),
            TimeProvider.System,
            new CountingLogger<TelegramWorkerCycle>());
        var service = new TelegramWorkerHostedService(cycle, settings, logger);

        await service.StartAsync(CancellationToken.None);
        await Task.Delay(1500);
        var stopped = DateTimeOffset.UtcNow;
        await service.StopAsync(CancellationToken.None);

        Assert.True(DateTimeOffset.UtcNow - stopped < TimeSpan.FromSeconds(5));
        // Con 1.5 s y 250 ms de espera caben ~6 ciclos; un bucle sin control acumularía miles.
        Assert.InRange(logger.Warnings, 2, 10);
        Assert.DoesNotContain(logger.Messages, message => message.Contains(Token) || message.Contains("contrasena-incorrecta"));
    }

    private sealed class EmptyCatalog : IProductCatalogReader
    {
        public Task<IReadOnlyList<Product>> GetActiveByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<Product>>([]);
    }

    private sealed class EmptyBots : IBotConfigRepository
    {
        public Task<IReadOnlyList<BotConfig>> GetActiveByTenantAsync(Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<BotConfig>>([]);
    }

    private sealed class NoLlm : ILlmProvider
    {
        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private sealed class NoTransport : ITelegramOutboundTransport
    {
        public Task<Akryonix.BotIa.Core.Messages.OutboundDeliveryResult> SendTextAsync(
            TelegramSendRequest request, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class NullObserver : ILlmGenerationObserver
    {
        public void Observe(LlmGenerationEvent generationEvent)
        {
        }
    }

    private sealed class CountingLogger<T> : ILogger<T>
    {
        private readonly List<string> messages = [];

        public int Warnings { get; private set; }

        public IReadOnlyList<string> Messages
        {
            get
            {
                lock (messages)
                {
                    return messages.ToArray();
                }
            }
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            lock (messages)
            {
                messages.Add(formatter(state, exception) + (exception?.ToString() ?? string.Empty));
                if (logLevel == LogLevel.Warning)
                {
                    Warnings++;
                }
            }
        }
    }
}
