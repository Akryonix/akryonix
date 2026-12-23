using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>Cantidad de entregas que cambió una conciliación.</summary>
public sealed record TelegramReconciliationResult(int UncertainCount, int FailedCount)
{
    public int Total => UncertainCount + FailedCount;
}

/// <summary>
/// Concilia entregas salientes de Telegram que quedaron sin dueño tras agotarse o terminar su job.
/// <list type="bullet">
///   <item><c>sending</c> cuyo job dueño ya es terminal: pasa a <c>uncertain</c> sin reenviar nunca.</item>
///   <item><c>pending</c> cuyos intentos están agotados (hay un job de envío <c>failed</c> y ninguno
///   <c>pending</c> o <c>processing</c>): pasa a <c>failed</c> y el mensaje a <c>failed</c>.</item>
/// </list>
/// Nunca toca entregas <c>sent</c>, una reserva con job activo, ni <c>next_attempt_at</c> de un reintento
/// vigente, y nunca reinicia intentos. Cada transición es un UPDATE guardado por estado dentro de una
/// transacción del tenant (RLS y filtro explícito).
/// </summary>
public sealed class TelegramOutboundDeliveryReconciler(NpgsqlDataSource dataSource)
{
    // Un job terminal ya no puede finalizar la reserva: nadie más la confirmará.
    private const string MarkInterruptedSendingUncertain = """
        UPDATE telegram_outbound_deliveries d
        SET status = 'uncertain',
            reason_code = @reason,
            next_attempt_at = NULL,
            completed_at = @now
        WHERE d.tenant_id = @tenant_id
          AND d.status = 'sending'
          AND EXISTS (
              SELECT 1 FROM jobs j
              WHERE j.tenant_id = d.tenant_id
                AND j.id = d.last_job_id
                AND j.product_code = @product_code
                AND j.job_type = 'send_outbound_message'
                AND j.status IN ('failed', 'completed'))
        """;

    private const string FindStrandedPending = """
        SELECT d.id, d.outbound_message_id
        FROM telegram_outbound_deliveries d
        WHERE d.tenant_id = @tenant_id
          AND d.status = 'pending'
          AND EXISTS (
              SELECT 1 FROM jobs j
              WHERE j.tenant_id = d.tenant_id
                AND j.product_code = @product_code
                AND j.job_type = 'send_outbound_message'
                AND j.status = 'failed'
                AND j.payload->>'outbound_message_id' = d.outbound_message_id::text)
          AND NOT EXISTS (
              SELECT 1 FROM jobs j
              WHERE j.tenant_id = d.tenant_id
                AND j.product_code = @product_code
                AND j.job_type = 'send_outbound_message'
                AND j.status IN ('pending', 'processing')
                AND j.payload->>'outbound_message_id' = d.outbound_message_id::text)
        FOR UPDATE OF d SKIP LOCKED
        """;

    private const string MarkStrandedFailed = """
        UPDATE telegram_outbound_deliveries
        SET status = 'failed',
            reason_code = @reason,
            next_attempt_at = NULL,
            completed_at = @now
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND status = 'pending'
        """;

    /// <summary>Concilia las entregas de un tenant y devuelve cuántas cambió.</summary>
    public async Task<TelegramReconciliationResult> ReconcileAsync(
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (tenantId == Guid.Empty)
        {
            throw new ArgumentException("El tenant es obligatorio.", nameof(tenantId));
        }

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);

        int uncertain;
        await using (var command = scope.CreateCommand(MarkInterruptedSendingUncertain))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("product_code", PostgresJobQueue.ProductCode);
            command.Parameters.AddWithValue("reason", OutboundDeliveryReason.InterruptedSendingReservation);
            command.Parameters.AddWithValue("now", now.ToUniversalTime());
            uncertain = await command.ExecuteNonQueryAsync(cancellationToken);
        }

        var stranded = new List<(Guid DeliveryId, Guid MessageId)>();
        await using (var command = scope.CreateCommand(FindStrandedPending))
        {
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("product_code", PostgresJobQueue.ProductCode);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                stranded.Add((reader.GetGuid(0), reader.GetGuid(1)));
            }
        }

        var failed = 0;
        foreach (var (deliveryId, messageId) in stranded)
        {
            await PostgresMessageRepository.MarkOutboundFailedAsync(scope, tenantId, messageId, cancellationToken);
            await using var command = scope.CreateCommand(MarkStrandedFailed);
            command.Parameters.AddWithValue("tenant_id", tenantId);
            command.Parameters.AddWithValue("id", deliveryId);
            command.Parameters.AddWithValue("reason", OutboundDeliveryReason.RetryAttemptsExhausted);
            command.Parameters.AddWithValue("now", now.ToUniversalTime());
            failed += await command.ExecuteNonQueryAsync(cancellationToken);
        }

        await scope.CommitAsync(cancellationToken);
        return new TelegramReconciliationResult(uncertain, failed);
    }
}
