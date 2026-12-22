using Akryonix.BotIa.Core.Webhooks;

namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Registra de forma atómica un webhook de Telegram ya autenticado: guarda el evento y encola su
/// job, o ninguno de los dos.
/// </summary>
public interface ITelegramWebhookIngestor
{
    /// <summary>
    /// Resuelve el tenant y el canal por la cuenta externa (nunca por el cuerpo), guarda el evento y
    /// encola un job que solo referencia al evento guardado.
    /// </summary>
    Task<WebhookIngestionOutcome> IngestAsync(
        string externalAccountId,
        TelegramWebhookUpdate update,
        CancellationToken cancellationToken);
}
