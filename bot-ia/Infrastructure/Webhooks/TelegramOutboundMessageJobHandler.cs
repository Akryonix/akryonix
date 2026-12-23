using System.Globalization;
using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>
/// Entrega de forma persistente un mensaje saliente en cola de Telegram.
/// <para>
/// Se divide en tres etapas con fronteras transaccionales explícitas:
/// </para>
/// <list type="number">
///   <item>Transacción 1: valida reclamación, identidades persistidas, precondiciones de supresión y reserva el envío en <c>sending</c>.</item>
///   <item>Sin transacción: resuelve credenciales del canal exacto y ejecuta el envío HTTP sin retener bloqueos de PostgreSQL.</item>
///   <item>Transacción 2: valida reclamación y propiedad de la reserva y confirma el resultado de forma atómica.</item>
/// </list>
/// <para>
/// No garantiza entrega externa exactly-once: ante timeouts, resultados ambiguos o reservas <c>sending</c>
/// interrumpidas, persiste <c>uncertain</c> y evita reenvíos automáticos ciegos.
/// </para>
/// </summary>
public sealed class TelegramOutboundMessageJobHandler : IJobHandler
{
    private const string ValidateClaim = """
        SELECT 1
        FROM jobs
        WHERE tenant_id = @tenant_id
          AND id = @job_id
          AND product_code = @product_code
          AND job_type = 'send_outbound_message'
          AND status = 'processing'
          AND attempts = @attempt
          AND locked_at = @locked_at
        FOR UPDATE
        """;

    private const string LoadOutboundContext = """
        SELECT m.conversation_id, m.direction, m.sender_type, m.message_type, m.content, m.status,
               conv.channel_id, conv.contact_id, conv.status,
               c.channel_id, c.external_user_id,
               ch.channel_type, ch.external_account_id, ch.is_active,
               p.id, p.channel_id, p.contact_id, p.conversation_id, p.status, p.outcome, p.telegram_chat_id
        FROM messages m
        JOIN conversations conv ON conv.tenant_id = m.tenant_id AND conv.id = m.conversation_id
        JOIN contacts c ON c.tenant_id = conv.tenant_id AND c.id = conv.contact_id
        JOIN channels ch ON ch.tenant_id = conv.tenant_id AND ch.id = conv.channel_id
        LEFT JOIN telegram_inbound_processing p
               ON p.tenant_id = m.tenant_id AND p.outbound_message_id = m.id
        WHERE m.tenant_id = @tenant_id
          AND m.id = @outbound_message_id
        FOR UPDATE OF m, conv
        FOR SHARE OF c, ch
        """;

    private const string LoadDeliveryForUpdate = """
        SELECT id, channel_id, contact_id, conversation_id, inbound_processing_id, telegram_chat_id,
               status, next_attempt_at,
               (last_job_id = @job_id AND last_job_attempt = @attempt AND last_job_locked_at = @locked_at) AS is_same_claim,
               (last_job_id = @job_id AND (last_job_attempt < @attempt OR (last_job_attempt = @attempt AND last_job_locked_at < @locked_at))) AS is_previous_claim_of_same_job
        FROM telegram_outbound_deliveries
        WHERE tenant_id = @tenant_id
          AND outbound_message_id = @outbound_message_id
        FOR UPDATE
        """;

    private const string LoadDeliveryByIdForUpdate = """
        SELECT status,
               (last_job_id = @job_id AND last_job_attempt = @attempt AND last_job_locked_at = @locked_at) AS is_same_claim
        FROM telegram_outbound_deliveries
        WHERE tenant_id = @tenant_id
          AND id = @id
        FOR UPDATE
        """;

    private const string InsertPendingDelivery = """
        INSERT INTO telegram_outbound_deliveries
            (id, tenant_id, channel_id, contact_id, conversation_id, outbound_message_id,
             inbound_processing_id, telegram_chat_id, status)
        VALUES
            (@id, @tenant_id, @channel_id, @contact_id, @conversation_id, @outbound_message_id,
             @inbound_processing_id, @telegram_chat_id, 'pending')
        """;

    private const string ReserveSending = """
        UPDATE telegram_outbound_deliveries
        SET status = 'sending',
            attempt_count = attempt_count + 1,
            last_job_id = @job_id,
            last_job_attempt = @attempt,
            last_job_locked_at = @locked_at,
            sending_started_at = @now,
            next_attempt_at = NULL,
            reason_code = NULL,
            provider_error_code = NULL
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND status = 'pending'
        """;

    private const string MarkDeliverySent = """
        UPDATE telegram_outbound_deliveries
        SET status = 'sent',
            provider_message_id = @provider_message_id,
            reason_code = NULL,
            provider_error_code = NULL,
            next_attempt_at = NULL,
            completed_at = @completed_at
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND status = 'sending'
        """;

    private const string MarkDeliveryPendingRetry = """
        UPDATE telegram_outbound_deliveries
        SET status = 'pending',
            reason_code = @reason_code,
            provider_error_code = @provider_error_code,
            next_attempt_at = @next_attempt_at,
            sending_started_at = NULL,
            last_job_id = NULL,
            last_job_attempt = NULL,
            last_job_locked_at = NULL
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND status = 'sending'
        """;

    private const string MarkDeliveryTerminal = """
        UPDATE telegram_outbound_deliveries
        SET status = @status,
            reason_code = @reason_code,
            provider_error_code = @provider_error_code,
            next_attempt_at = NULL,
            completed_at = @completed_at
        WHERE tenant_id = @tenant_id
          AND id = @id
        """;

    private readonly NpgsqlDataSource dataSource;
    private readonly ITelegramBotTokenResolver tokenResolver;
    private readonly ITelegramOutboundTransport transport;
    private readonly TimeProvider timeProvider;
    private readonly Func<TenantTransaction, CancellationToken, Task>? beforeConfirmation;

    public TelegramOutboundMessageJobHandler(
        NpgsqlDataSource dataSource,
        ITelegramBotTokenResolver tokenResolver,
        ITelegramOutboundTransport transport,
        TimeProvider timeProvider,
        Func<TenantTransaction, CancellationToken, Task>? beforeConfirmation = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(tokenResolver);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(timeProvider);

        this.dataSource = dataSource;
        this.tokenResolver = tokenResolver;
        this.transport = transport;
        this.timeProvider = timeProvider;
        this.beforeConfirmation = beforeConfirmation;
    }

    public JobType SupportedType => JobType.SendOutboundMessage;

    public async Task<JobExecutionResult> ExecuteAsync(
        ClaimedJob job,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        cancellationToken.ThrowIfCancellationRequested();

        if (job.Type != SupportedType ||
            !TryReadOutboundMessageId(job.PayloadJson, out var outboundMessageId))
        {
            return JobExecutionResult.TerminalFailure();
        }

        // Etapa 1: validar reclamación, identidades persistidas, supresión y reservar envío.
        var reserved = await ReserveAsync(job, outboundMessageId, cancellationToken);
        if (reserved.Result is not null)
        {
            return reserved.Result;
        }

        var reservation = reserved.Reservation!;

        // Etapa 2: resolver credenciales y enviar por HTTP sin transacciones abiertas.
        var outcome = await DispatchAsync(reservation, cancellationToken);

        // Etapa 3: confirmar el resultado de forma atómica validando reclamación y reserva.
        return await FinalizeAsync(job, reservation, outcome, cancellationToken);
    }

    internal static bool TryReadOutboundMessageId(string payloadJson, out Guid outboundMessageId)
    {
        outboundMessageId = Guid.Empty;
        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            var root = document.RootElement;
            return root.ValueKind == JsonValueKind.Object &&
                   root.EnumerateObject().Count() == 1 &&
                   root.TryGetProperty("outbound_message_id", out var property) &&
                   property.ValueKind == JsonValueKind.String &&
                   Guid.TryParse(property.GetString(), out outboundMessageId) &&
                   outboundMessageId != Guid.Empty;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<ReserveResult> ReserveAsync(
        ClaimedJob job,
        Guid outboundMessageId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        if (!await HasCurrentClaimAsync(scope, job, cancellationToken))
        {
            return ReserveResult.Finished(JobExecutionResult.Completed());
        }

        var context = await LoadContextAsync(scope, job.TenantId, outboundMessageId, cancellationToken);
        if (context is null || !IsValidContext(context, out var canonicalChatId))
        {
            return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
        }

        var existing = await LoadDeliveryAsync(scope, job, outboundMessageId, cancellationToken);
        var now = timeProvider.GetUtcNow();
        Guid deliveryId;

        if (existing is not null)
        {
            if (existing.ChannelId != context.ChannelId ||
                existing.ContactId != context.ContactId ||
                existing.ConversationId != context.ConversationId ||
                existing.InboundProcessingId != context.InboundProcessingId ||
                existing.TelegramChatId != canonicalChatId)
            {
                return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
            }

            switch (existing.Status)
            {
                case "sent":
                case "suppressed":
                    return ReserveResult.Finished(JobExecutionResult.Completed());
                case "failed":
                case "uncertain":
                    return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
                case "sending":
                    if (existing.IsPreviousClaimOfSameJob)
                    {
                        await MarkTerminalAsync(
                            scope,
                            job.TenantId,
                            existing.Id,
                            "uncertain",
                            OutboundDeliveryReason.InterruptedSendingReservation,
                            providerErrorCode: null,
                            now,
                            cancellationToken);
                        await scope.CommitAsync(cancellationToken);
                        return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
                    }

                    // Otra ejecución concurrente ya posee la reserva activa: no reenviar ni sobrescribir.
                    return ReserveResult.Finished(JobExecutionResult.Completed());
                case "pending":
                    if (context.MessageStatus != "queued")
                    {
                        await MarkTerminalAsync(
                            scope,
                            job.TenantId,
                            existing.Id,
                            "failed",
                            OutboundDeliveryReason.InvalidMessageState,
                            providerErrorCode: null,
                            now,
                            cancellationToken);
                        await scope.CommitAsync(cancellationToken);
                        return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
                    }

                    if (existing.NextAttemptAt is { } nextAttemptAt && now < nextAttemptAt)
                    {
                        await scope.CommitAsync(cancellationToken);
                        return ReserveResult.Finished(JobExecutionResult.Retry(nextAttemptAt));
                    }

                    deliveryId = existing.Id;
                    break;
                default:
                    return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
            }
        }
        else
        {
            if (context.MessageStatus != "queued")
            {
                return ReserveResult.Finished(JobExecutionResult.TerminalFailure());
            }

            deliveryId = Guid.CreateVersion7();
            await InsertPendingAsync(
                scope,
                deliveryId,
                job.TenantId,
                context,
                outboundMessageId,
                canonicalChatId,
                cancellationToken);
        }

        var suppressionReason = GetSuppressionReason(context);
        if (suppressionReason is not null)
        {
            await MarkTerminalAsync(
                scope,
                job.TenantId,
                deliveryId,
                "suppressed",
                suppressionReason,
                providerErrorCode: null,
                now,
                cancellationToken);
            await scope.CommitAsync(cancellationToken);
            return ReserveResult.Finished(JobExecutionResult.Completed());
        }

        await MarkReservedSendingAsync(scope, job, deliveryId, now, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return ReserveResult.Reserved(new DeliveryReservation(
            deliveryId,
            outboundMessageId,
            context.ConversationId,
            new TelegramChannelAccount(job.TenantId, context.ChannelId, context.ExternalAccountId),
            canonicalChatId,
            context.Content!));
    }

    private async Task<OutboundDeliveryResult> DispatchAsync(
        DeliveryReservation reservation,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? botToken;
        try
        {
            botToken = await tokenResolver.ResolveBotTokenAsync(reservation.Account, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return OutboundDeliveryResult.Permanent(OutboundDeliveryReason.InvalidCredentials);
        }

        if (string.IsNullOrWhiteSpace(botToken))
        {
            return OutboundDeliveryResult.Permanent(OutboundDeliveryReason.MissingCredentials);
        }

        try
        {
            var request = new TelegramSendRequest(
                reservation.Account,
                botToken,
                reservation.ChatId,
                reservation.Text);
            return await transport.SendTextAsync(request, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return OutboundDeliveryResult.Ambiguous(OutboundDeliveryReason.TransportError);
        }
    }

    private async Task<JobExecutionResult> FinalizeAsync(
        ClaimedJob job,
        DeliveryReservation reservation,
        OutboundDeliveryResult result,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        if (!await HasCurrentClaimAsync(scope, job, cancellationToken))
        {
            return JobExecutionResult.Completed();
        }

        var current = await LoadDeliveryByIdAsync(scope, job, reservation.DeliveryId, cancellationToken);
        if (current is not { Status: "sending", IsSameClaim: true })
        {
            return JobExecutionResult.Completed();
        }

        if (beforeConfirmation is not null)
        {
            await beforeConfirmation(scope, cancellationToken);
        }

        var now = timeProvider.GetUtcNow();
        switch (result.Outcome)
        {
            case OutboundDeliveryOutcome.Sent:
                var providerMessageId = result.ProviderMessageId!.Value;
                var externalMessageId = ExternalMessageId(
                    reservation.Account.ChannelId,
                    reservation.ChatId,
                    providerMessageId);
                if (!await PostgresMessageRepository.MarkOutboundSentAsync(
                        scope, job.TenantId, reservation.OutboundMessageId, externalMessageId, cancellationToken))
                {
                    throw new InvalidOperationException("No se pudo marcar como enviado el mensaje saliente.");
                }

                await PostgresConversationRepository.RecordOutboundActivityAsync(
                    scope, job.TenantId, reservation.ConversationId, now, cancellationToken);
                await MarkSentAsync(scope, job.TenantId, reservation.DeliveryId, providerMessageId, now, cancellationToken);
                await scope.CommitAsync(cancellationToken);
                return JobExecutionResult.Completed();

            case OutboundDeliveryOutcome.RetryableFailure:
                if (OutboundDeliveryRetryPolicy.ShouldRetry(result, job.Attempt, job.MaxAttempts))
                {
                    var retryAt = OutboundDeliveryRetryPolicy.ComputeRetryAt(now, job.Attempt, result.RetryAfter);
                    if (retryAt is null)
                    {
                        await MarkTerminalAsync(
                            scope,
                            job.TenantId,
                            reservation.DeliveryId,
                            "uncertain",
                            OutboundDeliveryReason.AmbiguousResponse,
                            result.ProviderErrorCode,
                            now,
                            cancellationToken);
                        await scope.CommitAsync(cancellationToken);
                        return JobExecutionResult.TerminalFailure();
                    }

                    await MarkPendingRetryAsync(
                        scope,
                        job.TenantId,
                        reservation.DeliveryId,
                        result.ReasonCode!,
                        result.ProviderErrorCode,
                        retryAt.Value,
                        cancellationToken);
                    await scope.CommitAsync(cancellationToken);
                    return JobExecutionResult.Retry(retryAt.Value);
                }

                await PostgresMessageRepository.MarkOutboundFailedAsync(
                    scope, job.TenantId, reservation.OutboundMessageId, cancellationToken);
                await MarkTerminalAsync(
                    scope,
                    job.TenantId,
                    reservation.DeliveryId,
                    "failed",
                    OutboundDeliveryReason.RetryAttemptsExhausted,
                    result.ProviderErrorCode,
                    now,
                    cancellationToken);
                await scope.CommitAsync(cancellationToken);
                return JobExecutionResult.TerminalFailure();

            case OutboundDeliveryOutcome.PermanentFailure:
                await PostgresMessageRepository.MarkOutboundFailedAsync(
                    scope, job.TenantId, reservation.OutboundMessageId, cancellationToken);
                await MarkTerminalAsync(
                    scope,
                    job.TenantId,
                    reservation.DeliveryId,
                    "failed",
                    result.ReasonCode!,
                    result.ProviderErrorCode,
                    now,
                    cancellationToken);
                await scope.CommitAsync(cancellationToken);
                return JobExecutionResult.TerminalFailure();

            default:
                await MarkTerminalAsync(
                    scope,
                    job.TenantId,
                    reservation.DeliveryId,
                    "uncertain",
                    result.ReasonCode ?? OutboundDeliveryReason.AmbiguousResponse,
                    result.ProviderErrorCode,
                    now,
                    cancellationToken);
                await scope.CommitAsync(cancellationToken);
                return JobExecutionResult.TerminalFailure();
        }
    }

    private static bool IsValidContext(OutboundContext context, out long chatId)
    {
        chatId = 0;
        if (context.Direction != "outbound" ||
            context.SenderType is not ("bot" or "system") ||
            context.MessageType != "text" ||
            context.Content is null ||
            context.ChannelType != "telegram" ||
            context.ConversationChannelId != context.ContactChannelId ||
            context.InboundProcessingId == Guid.Empty ||
            context.ProcessingStatus != "completed" ||
            context.ProcessingOutcome != "reply_queued" ||
            context.ProcessingChannelId != context.ChannelId ||
            context.ProcessingContactId != context.ContactId ||
            context.ProcessingConversationId != context.ConversationId ||
            string.IsNullOrWhiteSpace(context.ExternalAccountId) ||
            context.ProcessingTelegramChatId is null)
        {
            return false;
        }

        chatId = context.ProcessingTelegramChatId.Value;
        return string.Equals(
            context.ContactExternalUserId,
            chatId.ToString(CultureInfo.InvariantCulture),
            StringComparison.Ordinal);
    }

    private static string? GetSuppressionReason(OutboundContext context)
    {
        if (!context.ChannelIsActive)
        {
            return OutboundDeliveryReason.ChannelInactive;
        }

        return context.ConversationStatus switch
        {
            "bot" => null,
            "human" => OutboundDeliveryReason.ConversationHumanAttending,
            _ => OutboundDeliveryReason.ConversationClosed,
        };
    }

    private static string ExternalMessageId(Guid channelId, long chatId, long providerMessageId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"tg:{channelId:D}:{chatId}:{providerMessageId}");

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

    private static async Task<OutboundContext?> LoadContextAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid outboundMessageId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LoadOutboundContext);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("outbound_message_id", outboundMessageId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new OutboundContext(
            ConversationId: reader.GetGuid(0),
            Direction: reader.GetString(1),
            SenderType: reader.GetString(2),
            MessageType: reader.GetString(3),
            Content: reader.IsDBNull(4) ? null : reader.GetString(4),
            MessageStatus: reader.GetString(5),
            ConversationChannelId: reader.GetGuid(6),
            ContactId: reader.GetGuid(7),
            ConversationStatus: reader.GetString(8),
            ContactChannelId: reader.GetGuid(9),
            ContactExternalUserId: reader.GetString(10),
            ChannelType: reader.GetString(11),
            ExternalAccountId: reader.GetString(12),
            ChannelIsActive: reader.GetBoolean(13),
            InboundProcessingId: reader.IsDBNull(14) ? Guid.Empty : reader.GetGuid(14),
            ProcessingChannelId: reader.IsDBNull(15) ? Guid.Empty : reader.GetGuid(15),
            ProcessingContactId: reader.IsDBNull(16) ? Guid.Empty : reader.GetGuid(16),
            ProcessingConversationId: reader.IsDBNull(17) ? Guid.Empty : reader.GetGuid(17),
            ProcessingStatus: reader.IsDBNull(18) ? null : reader.GetString(18),
            ProcessingOutcome: reader.IsDBNull(19) ? null : reader.GetString(19),
            ProcessingTelegramChatId: reader.IsDBNull(20) ? null : reader.GetInt64(20));
    }

    private static async Task<ExistingDelivery?> LoadDeliveryAsync(
        TenantTransaction scope,
        ClaimedJob job,
        Guid outboundMessageId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LoadDeliveryForUpdate);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("outbound_message_id", outboundMessageId);
        command.Parameters.AddWithValue("job_id", job.Id);
        command.Parameters.AddWithValue("attempt", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new ExistingDelivery(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetGuid(3),
                reader.GetGuid(4),
                reader.GetInt64(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                !reader.IsDBNull(8) && reader.GetBoolean(8),
                !reader.IsDBNull(9) && reader.GetBoolean(9))
            : null;
    }

    private static async Task<(string Status, bool IsSameClaim)?> LoadDeliveryByIdAsync(
        TenantTransaction scope,
        ClaimedJob job,
        Guid deliveryId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LoadDeliveryByIdForUpdate);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("job_id", job.Id);
        command.Parameters.AddWithValue("attempt", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? (reader.GetString(0), !reader.IsDBNull(1) && reader.GetBoolean(1))
            : null;
    }

    private static async Task InsertPendingAsync(
        TenantTransaction scope,
        Guid id,
        Guid tenantId,
        OutboundContext context,
        Guid outboundMessageId,
        long chatId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(InsertPendingDelivery);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", context.ChannelId);
        command.Parameters.AddWithValue("contact_id", context.ContactId);
        command.Parameters.AddWithValue("conversation_id", context.ConversationId);
        command.Parameters.AddWithValue("outbound_message_id", outboundMessageId);
        command.Parameters.AddWithValue("inbound_processing_id", context.InboundProcessingId);
        command.Parameters.AddWithValue("telegram_chat_id", chatId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task MarkReservedSendingAsync(
        TenantTransaction scope,
        ClaimedJob job,
        Guid deliveryId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(ReserveSending);
        command.Parameters.AddWithValue("tenant_id", job.TenantId);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("job_id", job.Id);
        command.Parameters.AddWithValue("attempt", job.Attempt);
        command.Parameters.AddWithValue("locked_at", job.LockedAt.ToUniversalTime());
        command.Parameters.AddWithValue("now", now.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo reservar la entrega saliente.");
        }
    }

    private static async Task MarkSentAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid deliveryId,
        long providerMessageId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(MarkDeliverySent);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("provider_message_id", providerMessageId);
        command.Parameters.AddWithValue("completed_at", completedAt.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo confirmar la entrega saliente.");
        }
    }

    private static async Task MarkPendingRetryAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid deliveryId,
        string reasonCode,
        int? providerErrorCode,
        DateTimeOffset nextAttemptAt,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(MarkDeliveryPendingRetry);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("reason_code", reasonCode);
        AddNullableInt(command, "provider_error_code", providerErrorCode);
        command.Parameters.AddWithValue("next_attempt_at", nextAttemptAt.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo reprogramar la entrega saliente.");
        }
    }

    private static async Task MarkTerminalAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid deliveryId,
        string status,
        string reasonCode,
        int? providerErrorCode,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(MarkDeliveryTerminal);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", deliveryId);
        command.Parameters.AddWithValue("status", status);
        command.Parameters.AddWithValue("reason_code", reasonCode);
        AddNullableInt(command, "provider_error_code", providerErrorCode);
        command.Parameters.AddWithValue("completed_at", completedAt.ToUniversalTime());
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo actualizar el estado final de la entrega saliente.");
        }
    }

    private static void AddNullableInt(NpgsqlCommand command, string name, int? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Integer)
        {
            Value = value.HasValue ? value.Value : DBNull.Value,
        });

    private sealed record OutboundContext(
        Guid ConversationId,
        string Direction,
        string SenderType,
        string MessageType,
        string? Content,
        string MessageStatus,
        Guid ConversationChannelId,
        Guid ContactId,
        string ConversationStatus,
        Guid ContactChannelId,
        string ContactExternalUserId,
        string ChannelType,
        string ExternalAccountId,
        bool ChannelIsActive,
        Guid InboundProcessingId,
        Guid ProcessingChannelId,
        Guid ProcessingContactId,
        Guid ProcessingConversationId,
        string? ProcessingStatus,
        string? ProcessingOutcome,
        long? ProcessingTelegramChatId)
    {
        public Guid ChannelId => ConversationChannelId;
    }

    private sealed record ExistingDelivery(
        Guid Id,
        Guid ChannelId,
        Guid ContactId,
        Guid ConversationId,
        Guid InboundProcessingId,
        long TelegramChatId,
        string Status,
        DateTimeOffset? NextAttemptAt,
        bool IsSameClaim,
        bool IsPreviousClaimOfSameJob);

    private sealed record DeliveryReservation(
        Guid DeliveryId,
        Guid OutboundMessageId,
        Guid ConversationId,
        TelegramChannelAccount Account,
        long ChatId,
        string Text);

    private sealed record ReserveResult(JobExecutionResult? Result, DeliveryReservation? Reservation)
    {
        public static ReserveResult Finished(JobExecutionResult result) => new(result, null);

        public static ReserveResult Reserved(DeliveryReservation reservation) => new(null, reservation);
    }
}
