using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>
/// Convierte eventos persistidos de Telegram en el siguiente job durable, sin entregar mensajes.
/// </summary>
public sealed class TelegramWebhookEventJobHandler : IJobHandler
{
    private const string ValidateClaim = """
        SELECT 1
        FROM jobs
        WHERE tenant_id = @tenant_id
          AND id = @job_id
          AND product_code = @product_code
          AND job_type = 'process_webhook_event'
          AND status = 'processing'
          AND attempts = @attempt
          AND locked_at = @locked_at
        FOR UPDATE
        """;

    private const string LoadEvent = """
        SELECT channel_id, event_type, payload::text, status
        FROM webhook_events
        WHERE tenant_id = @tenant_id
          AND id = @event_id
        FOR UPDATE
        """;

    private const string MarkEvent = """
        UPDATE webhook_events
        SET status = @status,
            processed_at = @processed_at,
            last_error = NULL
        WHERE tenant_id = @tenant_id
          AND id = @event_id
        """;

    private readonly NpgsqlDataSource dataSource;
    private readonly TimeProvider timeProvider;
    private readonly WebhookJobInserter insertJob;

    public TelegramWebhookEventJobHandler(
        NpgsqlDataSource dataSource,
        TimeProvider timeProvider,
        WebhookJobInserter? insertJob = null)
    {
        this.dataSource = dataSource;
        this.timeProvider = timeProvider;
        this.insertJob = insertJob ?? PostgresJobQueue.EnqueueAsync;
    }

    public JobType SupportedType => JobType.ProcessWebhookEvent;

    public async Task<JobExecutionResult> ExecuteAsync(
        ClaimedJob job,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Type != SupportedType || !TryReadEventId(job.PayloadJson, out var eventId))
        {
            return JobExecutionResult.TerminalFailure();
        }

        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        if (!await HasCurrentClaimAsync(scope, job, cancellationToken))
        {
            return JobExecutionResult.Completed();
        }

        var storedEvent = await LoadEventAsync(scope, job.TenantId, eventId, cancellationToken);
        if (storedEvent is null)
        {
            return JobExecutionResult.TerminalFailure();
        }

        if (storedEvent.Value.Status is "processed" or "ignored")
        {
            await scope.CommitAsync(cancellationToken);
            return JobExecutionResult.Completed();
        }

        if (storedEvent.Value.Status != "pending")
        {
            return JobExecutionResult.TerminalFailure();
        }

        var classification = Classify(storedEvent.Value.EventType, storedEvent.Value.PayloadJson);
        if (classification == EventClassification.Malformed)
        {
            return JobExecutionResult.TerminalFailure();
        }

        if (classification == EventClassification.Supported)
        {
            var inboundJob = NewJob.Create(
                job.TenantId,
                JobType.ProcessInboundMessage,
                $$"""{"webhook_event_id":"{{eventId}}"}""",
                timeProvider.GetUtcNow());
            await insertJob(scope, inboundJob, cancellationToken);
        }

        await MarkEventAsync(
            scope,
            job.TenantId,
            eventId,
            classification == EventClassification.Supported ? "processed" : "ignored",
            timeProvider.GetUtcNow(),
            cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return JobExecutionResult.Completed();
    }

    private static bool TryReadEventId(string payloadJson, out Guid eventId)
    {
        eventId = Guid.Empty;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.EnumerateObject().Count() == 1 &&
                   root.TryGetProperty("webhook_event_id", out var property) &&
                   property.ValueKind == JsonValueKind.String &&
                   Guid.TryParse(property.GetString(), out eventId) &&
                   eventId != Guid.Empty;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task<bool> HasCurrentClaimAsync(
        TenantTransaction scope,
        ClaimedJob job,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(ValidateClaim);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("job_id", job.Id);
        command.Parameters.AddWithValue("product_code", PostgresJobQueue.ProductCode);
        command.Parameters.AddWithValue("attempt", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());
        return await command.ExecuteScalarAsync(cancellationToken) is not null;
    }

    private static async Task<StoredEvent?> LoadEventAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid eventId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LoadEvent);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("event_id", eventId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new StoredEvent(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3))
            : null;
    }

    private static async Task MarkEventAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid eventId,
        string status,
        DateTimeOffset processedAt,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(MarkEvent);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("event_id", eventId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.Add(new NpgsqlParameter("processed_at", NpgsqlDbType.TimestampTz)
        {
            Value = processedAt.ToUniversalTime(),
        });
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo actualizar el estado del evento webhook.");
        }
    }

    private static EventClassification Classify(string eventType, string payloadJson)
    {
        if (eventType != PostgresTelegramWebhookIngestor.EventType)
        {
            return EventClassification.Ignored;
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return EventClassification.Malformed;
            }

            if (!root.TryGetProperty("message", out var message))
            {
                return EventClassification.Ignored;
            }

            if (message.ValueKind != JsonValueKind.Object)
            {
                return EventClassification.Malformed;
            }

            if (!message.TryGetProperty("text", out var text))
            {
                return EventClassification.Ignored;
            }

            if (text.ValueKind != JsonValueKind.String || string.IsNullOrEmpty(text.GetString()) ||
                !message.TryGetProperty("message_id", out var messageId) ||
                messageId.ValueKind != JsonValueKind.Number ||
                !messageId.TryGetInt64(out var parsedMessageId) ||
                parsedMessageId < 0 ||
                !message.TryGetProperty("chat", out var chat) ||
                chat.ValueKind != JsonValueKind.Object ||
                !chat.TryGetProperty("type", out var chatType) ||
                chatType.ValueKind != JsonValueKind.String ||
                !chat.TryGetProperty("id", out var chatId) ||
                chatId.ValueKind != JsonValueKind.Number ||
                !chatId.TryGetInt64(out _))
            {
                return EventClassification.Malformed;
            }

            return chatType.GetString() == "private"
                ? EventClassification.Supported
                : EventClassification.Ignored;
        }
        catch (JsonException)
        {
            return EventClassification.Malformed;
        }
    }

    private readonly record struct StoredEvent(
        Guid ChannelId,
        string EventType,
        string PayloadJson,
        string Status);

    private enum EventClassification
    {
        Supported,
        Ignored,
        Malformed,
    }
}
