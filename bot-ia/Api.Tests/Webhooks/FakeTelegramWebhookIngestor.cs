using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Webhooks;

namespace Akryonix.BotIa.Api.Tests.Webhooks;

/// <summary>
/// Registrador de webhooks falso: no usa la base. La cola de jobs es global, así que las pruebas de la
/// API no crean jobs reales (podrían interferir con las pruebas de la cola); la persistencia real se
/// prueba en Infrastructure.Tests.
/// </summary>
public sealed class FakeTelegramWebhookIngestor : ITelegramWebhookIngestor
{
    public WebhookIngestionOutcome Outcome { get; set; } = WebhookIngestionOutcome.Accepted;

    public Exception? ExceptionToThrow { get; set; }

    public List<(string AccountId, TelegramWebhookUpdate Update)> Calls { get; } = [];

    public Task<WebhookIngestionOutcome> IngestAsync(
        string externalAccountId,
        TelegramWebhookUpdate update,
        CancellationToken cancellationToken)
    {
        Calls.Add((externalAccountId, update));
        return ExceptionToThrow is null ? Task.FromResult(Outcome) : throw ExceptionToThrow;
    }
}
