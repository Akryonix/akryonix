using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Commands;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.Contacts;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Orders;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Webhooks;

/// <summary>
/// Convierte un evento de Telegram ya clasificado en conversación, mensaje entrante y una respuesta en cola.
/// <para>
/// El procesamiento se divide en tres etapas con fronteras transaccionales explícitas:
/// </para>
/// <list type="number">
///   <item>Transacción 1: contacto, conversación, mensaje entrante y registro de procesamiento, atómicos.</item>
///   <item>Sin transacción: decisión y generación con IA (no se retienen conexiones ni bloqueos mientras se espera al proveedor).</item>
///   <item>Transacción 2: respuesta en estado <c>queued</c>, job <c>send_outbound_message</c> y cierre del registro, atómicos.</item>
/// </list>
/// <para>
/// Antes de cada transacción con efectos se valida y bloquea la reclamación vigente del job. El registro
/// <c>telegram_inbound_processing</c> (único por tenant, canal, chat y mensaje) es la fuente de verdad:
/// un job recuperado retoma desde él y, si ya está completo, no vuelve a llamar a la IA ni a encolar nada.
/// Limitación: si la generación termina pero la transacción 2 falla, el reintento regenera la respuesta.
/// </para>
/// <para>
/// No envía mensajes a Telegram ni marca nada como enviado; la entrega es de <c>send_outbound_message</c>.
/// La ventana de 24 horas de WhatsApp no se aplica a Telegram.
/// </para>
/// </summary>
public sealed class TelegramInboundMessageJobHandler : IJobHandler
{
    // Se leen más mensajes que el máximo del historial porque se descartan los posteriores al actual
    // y las respuestas en cola o fallidas; el límite de 20 lo aplica ConversationHistory.
    private const int HistoryFetchLimit = ConversationHistory.MaxMessages * 5;

    private const string ValidateClaim = """
        SELECT 1
        FROM jobs
        WHERE tenant_id = @tenant_id
          AND id = @job_id
          AND product_code = @product_code
          AND job_type = 'process_inbound_message'
          AND status = 'processing'
          AND attempts = @attempt
          AND locked_at = @locked_at
        FOR UPDATE
        """;

    private const string LoadEvent = """
        SELECT e.channel_id, e.event_type, e.payload::text, e.status, e.created_at, c.channel_type
        FROM webhook_events e
        JOIN channels c ON c.tenant_id = e.tenant_id AND c.id = e.channel_id
        WHERE e.tenant_id = @tenant_id
          AND e.id = @event_id
        FOR SHARE OF e
        """;

    private const string LoadProcessingByMessage = """
        SELECT p.id, p.webhook_event_id, p.contact_id, p.conversation_id,
               p.inbound_message_id, p.status, m.content, m.external_message_id, p.telegram_chat_id
        FROM telegram_inbound_processing p
        JOIN messages m ON m.tenant_id = p.tenant_id AND m.id = p.inbound_message_id
        WHERE p.tenant_id = @tenant_id
          AND p.channel_id = @channel_id
          AND p.telegram_chat_id = @chat_id
          AND p.telegram_message_id = @message_id
        FOR UPDATE OF p
        """;

    private const string InsertProcessing = """
        INSERT INTO telegram_inbound_processing
            (id, tenant_id, channel_id, webhook_event_id, telegram_chat_id, telegram_message_id,
             contact_id, conversation_id, inbound_message_id)
        VALUES
            (@id, @tenant_id, @channel_id, @event_id, @chat_id, @message_id,
             @contact_id, @conversation_id, @inbound_message_id)
        """;

    private const string LockProcessing = """
        SELECT status
        FROM telegram_inbound_processing
        WHERE tenant_id = @tenant_id
          AND id = @id
        FOR UPDATE
        """;

    private const string CompleteProcessing = """
        UPDATE telegram_inbound_processing
        SET status = 'completed',
            outcome = @outcome,
            outbound_message_id = @outbound_message_id,
            completed_at = @completed_at
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND status = 'inbound_persisted'
        """;

    private readonly NpgsqlDataSource dataSource;
    private readonly IBotConfigRepository botConfigs;
    private readonly IMessageRepository messages;
    private readonly PostgresConversationRepository conversations;
    private readonly BotReplyComposer replyComposer;
    private readonly TimeProvider timeProvider;
    private readonly WebhookJobInserter insertJob;
    private readonly CommercialExecutor commercialExecutor;

    public TelegramInboundMessageJobHandler(
        NpgsqlDataSource dataSource,
        IBotConfigRepository botConfigs,
        IMessageRepository messages,
        BotReplyComposer replyComposer,
        TimeProvider timeProvider,
        WebhookJobInserter? insertJob = null,
        TelegramAdminAllowlist? adminAllowlist = null)
    {
        ArgumentNullException.ThrowIfNull(dataSource);
        ArgumentNullException.ThrowIfNull(botConfigs);
        ArgumentNullException.ThrowIfNull(messages);
        ArgumentNullException.ThrowIfNull(replyComposer);
        ArgumentNullException.ThrowIfNull(timeProvider);

        this.dataSource = dataSource;
        this.botConfigs = botConfigs;
        this.messages = messages;
        this.replyComposer = replyComposer;
        this.timeProvider = timeProvider;
        this.insertJob = insertJob ?? PostgresJobQueue.EnqueueAsync;
        commercialExecutor = new CommercialExecutor(adminAllowlist);
        conversations = new PostgresConversationRepository(dataSource);
    }

    public JobType SupportedType => JobType.ProcessInboundMessage;

    public async Task<JobExecutionResult> ExecuteAsync(
        ClaimedJob job,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.Type != SupportedType ||
            !TelegramWebhookEventJobHandler.TryReadEventId(job.PayloadJson, out var eventId))
        {
            return JobExecutionResult.TerminalFailure();
        }

        var bots = await botConfigs.GetActiveByTenantAsync(job.TenantId, cancellationToken);

        // Etapa 1: persistir el mensaje entrante (idempotente).
        var persisted = await PersistInboundAsync(job, eventId, bots, cancellationToken);
        if (persisted.Result is not null)
        {
            return persisted.Result;
        }

        var state = persisted.State!;
        if (state.Completed)
        {
            return JobExecutionResult.Completed();
        }

        // Etapa 2: decidir y generar, sin transacciones abiertas.
        var conversation = await conversations.GetByIdAsync(job.TenantId, state.ConversationId, cancellationToken)
            ?? throw new InvalidOperationException("La conversación del mensaje entrante no existe.");
        var bot = BotConfigSelector.Select(bots, job.TenantId, state.ChannelId);
        var decision = InboundReplyPlanner.Decide(bot, conversation, timeProvider.GetUtcNow());

        ComposedReply? reply = null;
        PlannedCommercial? commercial = null;
        switch (decision.Action)
        {
            case InboundReplyAction.SendOutOfHoursMessage:
                reply = new ComposedReply(PredefinedReplies.OutsideBusinessHours, MessageSenderType.System, null);
                break;
            case InboundReplyAction.GenerateReply:
                var inbound = Message.InboundText(
                    state.InboundMessageId, job.TenantId, state.ConversationId, state.Text, null, state.ReceivedAt);
                // Comandos: ruta determinista, sin llamadas al modelo de IA.
                if (TelegramCommandParser.Parse(state.Text) is { } command)
                {
                    commercial = new PlannedCommercial(command, null, null, MessageSenderType.System);
                    break;
                }

                // «confirmo» sobre un resumen pendiente se resuelve de forma determinista, sin llamar al modelo.
                if (bot!.EnabledTools.Catalog &&
                    Akryonix.BotIa.Core.Orders.CustomerIntentGuard.IsExplicitConfirmation(state.Text) &&
                    await OrderStore.HasPendingConfirmationAsync(dataSource, job.TenantId, state.ContactId, cancellationToken))
                {
                    commercial = new PlannedCommercial(
                        null,
                        new Akryonix.BotIa.Core.Orders.CommercialIntent(
                            [new Akryonix.BotIa.Core.Orders.OrderIntent(Akryonix.BotIa.Core.Orders.OrderIntentKind.Confirm, null, [])]),
                        null,
                        MessageSenderType.System);
                    break;
                }

                var recent = await messages.ListRecentByConversationAsync(
                    job.TenantId, state.ConversationId, HistoryFetchLimit, cancellationToken);
                var draftState = bot!.EnabledTools.Catalog &&
                    await OrderStore.HasPendingConfirmationAsync(dataSource, job.TenantId, state.ContactId, cancellationToken)
                        ? DraftPromptState.PendingConfirmation
                        : DraftPromptState.None;
                var composed = await replyComposer.ComposeCommercialIntentAsync(
                    bot, state.Text, ConversationHistory.ToTurnsBefore(recent, inbound), draftState, cancellationToken);
                if (composed.Intent is not null)
                {
                    commercial = new PlannedCommercial(null, composed.Intent, composed.LlmResponse, MessageSenderType.Bot);
                }
                else
                {
                    reply = composed.Reply;
                }

                break;
        }

        var outcome = decision.Action switch
        {
            InboundReplyAction.NoActiveBot => ProcessingOutcome.NoActiveBot,
            InboundReplyAction.NoReply => ClosedOrHuman(conversation),
            _ => ProcessingOutcome.ReplyQueued,
        };

        // Etapa 3: confirmar el resultado (respuesta en cola + job + cierre) de forma atómica.
        return await CompleteAsync(job, state, outcome, reply, commercial, bot?.EnabledTools.Catalog == true, cancellationToken);
    }

    private static ProcessingOutcome ClosedOrHuman(Conversation conversation) =>
        conversation.IsOpen ? ProcessingOutcome.HumanAttending : ProcessingOutcome.ConversationClosed;

    private async Task<PersistResult> PersistInboundAsync(
        ClaimedJob job,
        Guid eventId,
        IReadOnlyList<BotConfig> bots,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        if (!await HasCurrentClaimAsync(scope, job, cancellationToken))
        {
            return PersistResult.Finished(JobExecutionResult.Completed());
        }

        var storedEvent = await LoadEventAsync(scope, job.TenantId, eventId, cancellationToken);
        if (storedEvent is null || storedEvent.Value.Status != "processed" ||
            storedEvent.Value.ChannelType != "telegram")
        {
            return PersistResult.Finished(JobExecutionResult.TerminalFailure());
        }

        var stored = storedEvent.Value;
        if (TelegramInboundMessageParser.Parse(stored.EventType, stored.PayloadJson, out var telegramMessage) !=
            TelegramUpdateKind.Supported || telegramMessage is null)
        {
            return PersistResult.Finished(JobExecutionResult.TerminalFailure());
        }

        // El upsert bloquea la fila del contacto hasta el commit: serializa el procesamiento del mismo
        // cliente y evita dos conversaciones abiertas simultáneas.
        var contact = await PostgresContactRepository.GetOrCreateAsync(
            scope,
            job.TenantId,
            stored.ChannelId,
            telegramMessage.ChatId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            telegramMessage.FullName,
            phone: null,
            cancellationToken);

        var externalMessageId = ExternalMessageId(stored.ChannelId, telegramMessage);
        var existing = await LoadProcessingAsync(
            scope,
            job.TenantId,
            stored.ChannelId,
            telegramMessage.ChatId,
            telegramMessage.MessageId,
            cancellationToken);
        if (existing is not null)
        {
            if (existing.ContactId != contact.Id ||
                existing.Text != telegramMessage.Text ||
                existing.ExternalMessageId != externalMessageId)
            {
                return PersistResult.Finished(JobExecutionResult.TerminalFailure());
            }

            if (existing.WebhookEventId != eventId)
            {
                // El evento original conserva la propiedad de una recuperación incompleta.
                return PersistResult.Finished(JobExecutionResult.Completed());
            }

            return PersistResult.WithState(new ProcessingState(
                existing.Id,
                stored.ChannelId,
                existing.ConversationId,
                existing.InboundMessageId,
                existing.Completed,
                telegramMessage.Text,
                stored.CreatedAt,
                existing.ContactId,
                telegramMessage.ChatId));
        }

        var bot = BotConfigSelector.Select(bots, job.TenantId, stored.ChannelId);
        var latest = await PostgresConversationRepository.GetLatestAsync(
            scope, job.TenantId, stored.ChannelId, contact.Id, cancellationToken);
        var resolved = InboundConversationResolver.Resolve(
            new InboundMessage(job.TenantId, stored.ChannelId, contact.Id, stored.CreatedAt),
            latest,
            newConversationId: Guid.CreateVersion7(),
            botConfigId: bot?.Id);

        if (resolved.IsNew)
        {
            await PostgresConversationRepository.AddAsync(scope, resolved.Conversation, cancellationToken);
        }
        else
        {
            await PostgresConversationRepository.UpdateAsync(scope, resolved.Conversation, cancellationToken);
        }

        var inbound = Message.InboundText(
            Guid.CreateVersion7(),
            job.TenantId,
            resolved.Conversation.Id,
            telegramMessage.Text,
            externalMessageId,
            stored.CreatedAt);
        if (!await PostgresMessageRepository.AddAsync(scope, inbound, cancellationToken))
        {
            // Sin registro de procesamiento, un mensaje con este id externo no debería existir.
            throw new InvalidOperationException("Ya existe un mensaje con el id externo del mensaje de Telegram.");
        }

        var processingId = Guid.CreateVersion7();
        await InsertProcessingAsync(
            scope, processingId, job.TenantId, stored.ChannelId, eventId, telegramMessage,
            contact.Id, resolved.Conversation.Id, inbound.Id, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return PersistResult.WithState(new ProcessingState(
            processingId,
            stored.ChannelId,
            resolved.Conversation.Id,
            inbound.Id,
            Completed: false,
            telegramMessage.Text,
            stored.CreatedAt,
            contact.Id,
            telegramMessage.ChatId));
    }

    private async Task<JobExecutionResult> CompleteAsync(
        ClaimedJob job,
        ProcessingState state,
        ProcessingOutcome outcome,
        ComposedReply? reply,
        PlannedCommercial? commercial,
        bool catalogEnabled,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, job.TenantId, cancellationToken);
        if (!await HasCurrentClaimAsync(scope, job, cancellationToken))
        {
            return JobExecutionResult.Completed();
        }

        if (await LockProcessingStatusAsync(scope, job.TenantId, state.Id, cancellationToken) != "inbound_persisted")
        {
            // Otra ejecución ya cerró este mensaje: no se persiste ni se encola nada más.
            return JobExecutionResult.Completed();
        }

        Guid? outboundMessageId = null;
        if (reply is not null || commercial is not null)
        {
            var current = await PostgresConversationRepository.GetByIdForUpdateAsync(
                scope, job.TenantId, state.ConversationId, cancellationToken);
            if (current is null || !current.BotCanRespond)
            {
                // La conversación cambió durante la generación: la respuesta se descarta.
                outcome = current is null ? ProcessingOutcome.ConversationClosed : ClosedOrHuman(current);
                reply = null;
                commercial = null;
            }
        }

        var now = timeProvider.GetUtcNow();
        if (commercial is not null)
        {
            // Los efectos de pedido e inventario y el texto de respuesta salen de esta misma transacción:
            // solo se informa lo que realmente se persiste, y el cierre del procesamiento (abajo) los hace idempotentes.
            var text = await commercialExecutor.ExecuteAsync(
                scope,
                new CommercialRequest(
                    job.TenantId, state.ChannelId, state.ContactId, state.ChatId, state.Id, now,
                    catalogEnabled, commercial.Command, commercial.Intent, state.Text),
                cancellationToken);
            reply = new ComposedReply(
                text,
                commercial.SenderType,
                commercial.LlmResponse is { } generated ? generated with { Text = text } : null);
        }

        if (reply is not null)
        {
            var outbound = Message.QueuedOutboundText(
                Guid.CreateVersion7(),
                job.TenantId,
                state.ConversationId,
                reply.SenderType,
                reply.Text,
                now,
                reply.LlmResponse);
            if (!await PostgresMessageRepository.AddAsync(scope, outbound, cancellationToken))
            {
                throw new InvalidOperationException("No se pudo guardar la respuesta en cola.");
            }

            await insertJob(
                scope,
                NewJob.Create(
                    job.TenantId,
                    JobType.SendOutboundMessage,
                    "{\"outbound_message_id\":\"" + outbound.Id.ToString("D") + "\"}",
                    now),
                cancellationToken);
            outboundMessageId = outbound.Id;
        }

        await MarkCompletedAsync(scope, job.TenantId, state.Id, outcome, outboundMessageId, now, cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return JobExecutionResult.Completed();
    }

    private static string ExternalMessageId(Guid channelId, TelegramPrivateTextMessage message) =>
        string.Create(
            System.Globalization.CultureInfo.InvariantCulture,
            $"tg:{channelId:D}:{message.ChatId}:{message.MessageId}");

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
            ? new StoredEvent(
                reader.GetGuid(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetFieldValue<DateTimeOffset>(4),
                reader.GetString(5))
            : null;
    }

    private static async Task<StoredProcessing?> LoadProcessingAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid channelId,
        long chatId,
        long messageId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LoadProcessingByMessage);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", channelId);
        command.Parameters.AddWithValue("chat_id", chatId);
        command.Parameters.AddWithValue("message_id", messageId);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new StoredProcessing(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.GetGuid(3),
                reader.GetGuid(4),
                reader.GetString(5) == "completed",
                reader.GetString(6),
                reader.GetString(7),
                reader.GetInt64(8))
            : null;
    }

    private static async Task InsertProcessingAsync(
        TenantTransaction scope,
        Guid id,
        Guid tenantId,
        Guid channelId,
        Guid eventId,
        TelegramPrivateTextMessage message,
        Guid contactId,
        Guid conversationId,
        Guid inboundMessageId,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(InsertProcessing);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", channelId);
        command.Parameters.AddWithValue("event_id", eventId);
        command.Parameters.AddWithValue("chat_id", message.ChatId);
        command.Parameters.AddWithValue("message_id", message.MessageId);
        command.Parameters.AddWithValue("contact_id", contactId);
        command.Parameters.AddWithValue("conversation_id", conversationId);
        command.Parameters.AddWithValue("inbound_message_id", inboundMessageId);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<string?> LockProcessingStatusAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid id,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(LockProcessing);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", id);
        return await command.ExecuteScalarAsync(cancellationToken) as string;
    }

    private static async Task MarkCompletedAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid id,
        ProcessingOutcome outcome,
        Guid? outboundMessageId,
        DateTimeOffset completedAt,
        CancellationToken cancellationToken)
    {
        await using var command = scope.CreateCommand(CompleteProcessing);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("outcome", OutcomeToDatabase(outcome));
        command.Parameters.Add(new NpgsqlParameter("outbound_message_id", NpgsqlDbType.Uuid)
        {
            Value = outboundMessageId.HasValue ? outboundMessageId.Value : DBNull.Value,
        });
        command.Parameters.Add(new NpgsqlParameter("completed_at", NpgsqlDbType.TimestampTz)
        {
            Value = completedAt.ToUniversalTime(),
        });
        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException("No se pudo cerrar el registro de procesamiento.");
        }
    }

    private static string OutcomeToDatabase(ProcessingOutcome outcome) => outcome switch
    {
        ProcessingOutcome.ReplyQueued => "reply_queued",
        ProcessingOutcome.NoActiveBot => "no_active_bot",
        ProcessingOutcome.HumanAttending => "human_attending",
        ProcessingOutcome.ConversationClosed => "conversation_closed",
        _ => throw new ArgumentOutOfRangeException(nameof(outcome)),
    };

    private enum ProcessingOutcome
    {
        ReplyQueued,
        NoActiveBot,
        HumanAttending,
        ConversationClosed,
    }

    private readonly record struct StoredEvent(
        Guid ChannelId,
        string EventType,
        string PayloadJson,
        string Status,
        DateTimeOffset CreatedAt,
        string ChannelType);

    private sealed record ProcessingState(
        Guid Id,
        Guid ChannelId,
        Guid ConversationId,
        Guid InboundMessageId,
        bool Completed,
        string Text,
        DateTimeOffset ReceivedAt,
        Guid ContactId,
        long ChatId);

    /// <summary>Acción comercial planificada (comando o intención de pedido) que se ejecuta al cerrar el procesamiento.</summary>
    private sealed record PlannedCommercial(
        TelegramCommand? Command,
        Akryonix.BotIa.Core.Orders.CommercialIntent? Intent,
        Akryonix.BotIa.Core.Abstractions.LlmResponse? LlmResponse,
        MessageSenderType SenderType);

    private sealed record StoredProcessing(
        Guid Id,
        Guid WebhookEventId,
        Guid ContactId,
        Guid ConversationId,
        Guid InboundMessageId,
        bool Completed,
        string Text,
        string ExternalMessageId,
        long ChatId);

    private sealed record PersistResult(JobExecutionResult? Result, ProcessingState? State)
    {
        public static PersistResult Finished(JobExecutionResult result) => new(result, null);

        public static PersistResult WithState(ProcessingState state) => new(null, state);
    }
}
