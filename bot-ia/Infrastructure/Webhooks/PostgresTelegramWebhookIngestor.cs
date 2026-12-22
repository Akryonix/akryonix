using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Webhooks;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>Inserta el job dentro de la transacción del webhook (sustituible solo en pruebas).</summary>
public delegate Task<Guid> WebhookJobInserter(TenantTransaction scope, NewJob job, CancellationToken cancellationToken);

/// <summary>
/// Implementación de <see cref="ITelegramWebhookIngestor"/> sobre PostgreSQL.
/// <para>
/// El canal se resuelve con <c>resolve_channel_tenant</c> y se confirma dentro de la
/// <see cref="TenantTransaction"/>. El evento (<c>webhook_events</c>) y el job se insertan en esa misma
/// transacción: si algo falla no queda ninguno. Los duplicados los descarta la restricción
/// <c>uq_webhook_events_dedupe</c> y no crean job.
/// </para>
/// </summary>
public sealed class PostgresTelegramWebhookIngestor : ITelegramWebhookIngestor
{
    public const string ChannelType = "telegram";
    public const string EventType = "telegram_update";

    private const string ResolveChannel = """
        SELECT channel_id, tenant_id, is_active FROM resolve_channel_tenant(@channel_type, @external_account_id)
        """;

    // FOR SHARE: evita que el canal se desactive o cambie mientras se guarda el evento.
    private const string ConfirmChannel = """
        SELECT is_active
        FROM channels
        WHERE tenant_id = @tenant_id
          AND id = @channel_id
          AND channel_type = @channel_type
          AND external_account_id = @external_account_id
        FOR SHARE
        """;

    private const string InsertEvent = """
        INSERT INTO webhook_events
            (tenant_id, channel_id, event_type, payload, payload_hash, telegram_update_id)
        VALUES
            (@tenant_id, @channel_id, @event_type, @payload, @payload_hash, @telegram_update_id)
        ON CONFLICT DO NOTHING
        RETURNING id
        """;

    private const string FindDuplicateUpdate = """
        SELECT 1
        FROM webhook_events
        WHERE tenant_id = @tenant_id
          AND channel_id = @channel_id
          AND telegram_update_id = @telegram_update_id
        """;

    private readonly NpgsqlDataSource _dataSource;
    private readonly TimeProvider _timeProvider;
    private readonly WebhookJobInserter _insertJob;

    public PostgresTelegramWebhookIngestor(
        NpgsqlDataSource dataSource,
        TimeProvider timeProvider,
        WebhookJobInserter? insertJob = null)
    {
        _dataSource = dataSource;
        _timeProvider = timeProvider;
        _insertJob = insertJob ?? PostgresJobQueue.EnqueueAsync;
    }

    public async Task<WebhookIngestionOutcome> IngestAsync(
        string externalAccountId,
        TelegramWebhookUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalAccountId);
        ArgumentNullException.ThrowIfNull(update);

        var channel = await ResolveChannelAsync(externalAccountId, cancellationToken);
        if (channel is null)
        {
            return WebhookIngestionOutcome.ChannelNotFound;
        }

        var (channelId, tenantId, _) = channel.Value;

        await using var scope = await TenantTransaction.BeginAsync(_dataSource, tenantId, cancellationToken);

        // Confirma dentro de la transacción del tenant que el canal existe, es suyo y sigue activo.
        bool? isActive;
        await using (var confirm = scope.CreateCommand(ConfirmChannel))
        {
            confirm.Parameters.AddWithValue("tenant_id", tenantId);
            confirm.Parameters.AddWithValue("channel_id", channelId);
            confirm.Parameters.AddWithValue("channel_type", ChannelType);
            confirm.Parameters.AddWithValue("external_account_id", externalAccountId);
            isActive = await confirm.ExecuteScalarAsync(cancellationToken) as bool?;
        }

        if (isActive is null)
        {
            return WebhookIngestionOutcome.ChannelNotFound;
        }

        if (isActive is false)
        {
            return WebhookIngestionOutcome.ChannelInactive;
        }

        Guid? eventId;
        await using (var insert = scope.CreateCommand(InsertEvent))
        {
            insert.Parameters.AddWithValue("tenant_id", tenantId);
            insert.Parameters.AddWithValue("channel_id", channelId);
            insert.Parameters.AddWithValue("event_type", EventType);
            insert.Parameters.Add(new NpgsqlParameter("payload", NpgsqlDbType.Jsonb) { Value = update.PayloadJson });
            insert.Parameters.AddWithValue("payload_hash", update.PayloadHash);
            insert.Parameters.AddWithValue("telegram_update_id", update.UpdateId);
            eventId = await insert.ExecuteScalarAsync(cancellationToken) as Guid?;
        }

        if (eventId is null)
        {
            await using var duplicate = scope.CreateCommand(FindDuplicateUpdate);
            duplicate.Parameters.AddWithValue("tenant_id", tenantId);
            duplicate.Parameters.AddWithValue("channel_id", channelId);
            duplicate.Parameters.AddWithValue("telegram_update_id", update.UpdateId);
            if (await duplicate.ExecuteScalarAsync(cancellationToken) is not null)
            {
                // Ya estaba guardado el mismo update de Telegram: no se crea otro job.
                return WebhookIngestionOutcome.Duplicate;
            }

            throw new InvalidOperationException("El evento webhook entró en conflicto con datos persistidos.");
        }

        // El job solo referencia el evento guardado; el payload de Telegram no se copia.
        var job = NewJob.Create(
            tenantId,
            JobType.ProcessWebhookEvent,
            $$"""{"webhook_event_id":"{{eventId.Value}}"}""",
            _timeProvider.GetUtcNow());
        await _insertJob(scope, job, cancellationToken);

        await scope.CommitAsync(cancellationToken);
        return WebhookIngestionOutcome.Accepted;
    }

    private async Task<(Guid ChannelId, Guid TenantId, bool IsActive)?> ResolveChannelAsync(
        string externalAccountId,
        CancellationToken cancellationToken)
    {
        await using var connection = await _dataSource.OpenConnectionAsync(cancellationToken);
        await using var command = new NpgsqlCommand(ResolveChannel, connection);
        command.Parameters.AddWithValue("channel_type", ChannelType);
        command.Parameters.AddWithValue("external_account_id", externalAccountId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetGuid(0), reader.GetGuid(1), reader.GetBoolean(2))
            : null;
    }
}
