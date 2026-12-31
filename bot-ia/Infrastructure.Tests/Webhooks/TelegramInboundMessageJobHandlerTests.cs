using System.Globalization;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

/// <summary>
/// Pruebas de integración del handler de mensajes entrantes de Telegram. Usan PostgreSQL local y un
/// proveedor LLM falso: no hay llamadas de red. Cada prueba crea su propio canal y limpia lo que crea.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TelegramInboundMessageJobHandlerTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;
    private static readonly DateTimeOffset LockedAt = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    // Lunes 7 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (dentro de horario).
    private static readonly DateTimeOffset MondayInHours = new(2026, 12, 7, 15, 0, 0, TimeSpan.Zero);

    // Domingo 13 de diciembre de 2026, 15:00 UTC = 10:00 en Quito (domingo sin horario).
    private static readonly DateTimeOffset SundayOutOfHours = new(2026, 12, 13, 15, 0, 0, TimeSpan.Zero);

    private const string WeekdayHoursFull = """
        {"time_zone":"America/Guayaquil","mode":"full","out_of_hours_message":"Atendemos de lunes a viernes.",
         "days":{"monday":[{"open":"08:00","close":"18:00"}]}}
        """;

    private const string WeekdayHoursHandoffOnly = """
        {"time_zone":"America/Guayaquil","mode":"handoff_only","out_of_hours_message":"Atendemos de lunes a viernes.",
         "days":{"monday":[{"open":"08:00","close":"18:00"}]}}
        """;

    private readonly List<(Guid TenantId, Guid ChannelId)> channels = [];
    private readonly List<(Guid TenantId, Guid JobId)> jobs = [];
    private readonly List<(Guid TenantId, Guid UserId)> users = [];
    private readonly ScriptedLlmProvider llm = new();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var (tenantId, channelId) in channels)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, """
                DELETE FROM jobs
                WHERE tenant_id = @t
                  AND (payload->>'outbound_message_id' IN (
                           SELECT m.id::text FROM messages m
                           JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id
                           WHERE c.tenant_id = @t AND c.channel_id = @c)
                       OR payload->>'webhook_event_id' IN (
                           SELECT id::text FROM webhook_events WHERE tenant_id = @t AND channel_id = @c))
                """, ("t", tenantId), ("c", channelId));
            await Execute(scope, "DELETE FROM channels WHERE tenant_id = @t AND id = @c", ("t", tenantId), ("c", channelId));
            await scope.CommitAsync(CancellationToken.None);
        }

        foreach (var (tenantId, jobId) in jobs)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, "DELETE FROM jobs WHERE tenant_id = @t AND id = @id", ("t", tenantId), ("id", jobId));
            await scope.CommitAsync(CancellationToken.None);
        }

        foreach (var (tenantId, userId) in users)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await Execute(scope, "DELETE FROM users WHERE tenant_id = @t AND id = @id", ("t", tenantId), ("id", userId));
            await scope.CommitAsync(CancellationToken.None);
        }
    }

    // ---------- Flujo principal ----------

    [Fact]
    public async Task ExecuteAsync_NewEvent_CreatesContactConversationMessageAndOneQueuedReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        // El JSON intenta imponer otro tenant y otro canal: el handler debe ignorarlos.
        var payload = Payload(chatId: 777, messageId: 10, "¿Tienen pan integral?")
            .Replace("\"text\"", $"\"tenant_id\":\"{OtherTenantId}\",\"channel_id\":\"{Guid.NewGuid()}\",\"text\"");
        var (eventId, job) = await SeedAsync(scenario, payload);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM contacts WHERE tenant_id = @t AND channel_id = @c AND external_user_id = '777'"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c AND status = 'bot' AND bot_config_id IS NOT NULL"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));

        var inbound = await ReadMessageAsync(scenario, "inbound");
        Assert.Equal("¿Tienen pan integral?", inbound.Content);
        Assert.Equal("received", inbound.Status);
        Assert.Equal($"tg:{scenario.ChannelId:D}:777:10", inbound.ExternalMessageId);

        var outbound = await ReadMessageAsync(scenario, "outbound");
        Assert.Equal("queued", outbound.Status);
        Assert.Equal("bot", outbound.SenderType);
        Assert.Equal(ScriptedLlmProvider.ReplyText, outbound.Content);

        var processing = Assert.Single(await ReadProcessingAsync(scenario));
        Assert.Equal(("completed", "reply_queued"), (processing.Status, processing.Outcome));
        Assert.Equal(outbound.Id, processing.OutboundMessageId);

        var outboundJob = Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Equal($$"""{"outbound_message_id": "{{outbound.Id}}"}""", outboundJob);
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM messages m WHERE m.tenant_id = @t AND m.status = 'sent' AND m.conversation_id IN (SELECT id FROM conversations WHERE tenant_id = @t AND channel_id = @c)"));
        Assert.Equal(0, await CountAsync(OtherScenario(scenario), "SELECT count(*) FROM contacts WHERE tenant_id = @t AND external_user_id = '777' AND channel_id = @c"));
        Assert.NotEqual(Guid.Empty, eventId);
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedProcessing_DoesNotDuplicateMessagesOrReplies()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var handler = CreateHandler();

        await handler.ExecuteAsync(job, CancellationToken.None);
        var second = await handler.ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, second.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_DifferentWebhookEventsForSameMessage_DoNotDuplicateProcessing()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, firstJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var (_, duplicateJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var handler = CreateHandler();

        await handler.ExecuteAsync(firstJob, CancellationToken.None);
        var duplicate = await handler.ExecuteAsync(duplicateJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, duplicate.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Single(await ReadProcessingAsync(scenario));
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentDuplicateEvents_GenerateAndQueueOnce()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, firstJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var (_, duplicateJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = async (_, _) =>
        {
            await Task.Delay(100);
            return new LlmResponse(ScriptedLlmProvider.ReplyText, 100, 20);
        };

        var results = await Task.WhenAll(
            CreateHandler().ExecuteAsync(firstJob, CancellationToken.None),
            CreateHandler().ExecuteAsync(duplicateJob, CancellationToken.None));

        Assert.All(results, result => Assert.Equal(JobExecutionOutcome.Completed, result.Outcome));
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Single(await ReadProcessingAsync(scenario));
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_IncompleteCanonicalRecord_RemainsRecoverableByOriginalEvent()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, originalJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var (_, duplicateJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = (_, _) => throw new InvalidOperationException("caída simulada");

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            CreateHandler().ExecuteAsync(originalJob, CancellationToken.None));
        var duplicate = await CreateHandler().ExecuteAsync(duplicateJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, duplicate.Outcome);
        Assert.Equal("inbound_persisted", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Single(llm.Requests);

        llm.Handler = null;
        var recovered = await CreateHandler().ExecuteAsync(originalJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, recovered.Outcome);
        Assert.Equal("completed", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal(2, llm.Requests.Count);
    }

    [Fact]
    public async Task ExecuteAsync_SameCanonicalIdentityWithDifferentContent_IsTerminalConflict()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, originalJob) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var (_, conflictingJob) = await SeedAsync(scenario, Payload(5, 1, "Contenido distinto"));
        var handler = CreateHandler();

        await handler.ExecuteAsync(originalJob, CancellationToken.None);
        var conflict = await handler.ExecuteAsync(conflictingJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, conflict.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_SameTelegramMessageIdInDifferentChannels_StoresBothMessages()
    {
        var first = await CreateScenarioAsync(withBot: true);
        var second = await CreateScenarioAsync(withBot: true);
        var third = await CreateScenarioAsync(withBot: true, tenantId: OtherTenantId);
        var handler = CreateHandler();

        foreach (var scenario in new[] { first, second, third })
        {
            var (_, job) = await SeedAsync(scenario, Payload(chatId: 42, messageId: 7, "Hola"));
            Assert.Equal(JobExecutionOutcome.Completed, (await handler.ExecuteAsync(job, CancellationToken.None)).Outcome);
        }

        foreach (var scenario in new[] { first, second, third })
        {
            Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
            Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
            Assert.Equal("reply_queued", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
        }

        Assert.Equal(3, llm.Requests.Count);
    }

    // ---------- Recuperación ----------

    [Fact]
    public async Task ExecuteAsync_RecoveryAfterInboundPersistedBeforeGeneration_ResumesWithoutDuplicatingInbound()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = (_, _) => throw new InvalidOperationException("caída simulada");

        await Assert.ThrowsAsync<InvalidOperationException>(() => CreateHandler().ExecuteAsync(job, CancellationToken.None));

        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("inbound_persisted", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Empty(await ReadOutboundJobsAsync(scenario));

        llm.Handler = null;
        var recovered = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, recovered.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("completed", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Single(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_RecoveryAfterReplyCommitted_DoesNotCallLlmOrEnqueueAgain()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        await CreateHandler().ExecuteAsync(job, CancellationToken.None);
        var callsBefore = llm.Requests.Count;
        llm.Handler = (_, _) => throw new InvalidOperationException("no debe llamarse al LLM");

        var recovered = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, recovered.Outcome);
        Assert.Equal(callsBefore, llm.Requests.Count);
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentExecution_PersistsOneInboundAndOneReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = async (_, _) =>
        {
            await Task.Delay(150);
            return new LlmResponse(ScriptedLlmProvider.ReplyText, 100, 20);
        };

        var results = await Task.WhenAll(
            CreateHandler().ExecuteAsync(job, CancellationToken.None),
            CreateHandler().ExecuteAsync(job, CancellationToken.None),
            CreateHandler().ExecuteAsync(job, CancellationToken.None));

        Assert.All(results, result => Assert.Equal(JobExecutionOutcome.Completed, result.Outcome));
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Single(await ReadProcessingAsync(scenario));
    }

    // ---------- Reclamación del job ----------

    [Fact]
    public async Task ExecuteAsync_ObsoleteClaimAtStart_ProducesNoSideEffects()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        await InvalidateClaimAsync(scenario, job);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(0, await CountMessagesAsync(scenario, "inbound"));
        Assert.Empty(await ReadProcessingAsync(scenario));
        Assert.Empty(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_StaleClaimDuringGeneration_CannotPersistReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = async (_, _) =>
        {
            await InvalidateClaimAsync(scenario, job);
            return new LlmResponse(ScriptedLlmProvider.ReplyText, 100, 20);
        };

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("inbound_persisted", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Empty(await ReadOutboundJobsAsync(scenario));
    }

    // ---------- Reglas de respuesta ----------

    [Fact]
    public async Task ExecuteAsync_HumanAttendedConversation_StoresInboundWithoutAutomaticReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        await CreateConversationAsync(scenario, chatId: 5, status: "human", lastInboundAt: DateTimeOffset.UtcNow.AddMinutes(-5));
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "¿Hay alguien?"));

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal("human_attending", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
        Assert.Empty(llm.Requests);
        Assert.Empty(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_ConversationBecomesHumanDuringGeneration_DiscardsReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = async (_, _) =>
        {
            await SetConversationStatusAsync(scenario, "human");
            return new LlmResponse(ScriptedLlmProvider.ReplyText, 100, 20);
        };

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("human_attending", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
        Assert.Empty(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_ConversationClosedDuringGeneration_DiscardsReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = async (_, _) =>
        {
            await SetConversationStatusAsync(scenario, "closed");
            return new LlmResponse(ScriptedLlmProvider.ReplyText, 100, 20);
        };

        await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("conversation_closed", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentHumanHandoff_PreservesAdvisorAndActivity()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var now = DateTimeOffset.UtcNow;
        var futureActivity = new DateTimeOffset(now.Ticks - (now.Ticks % 10), TimeSpan.Zero).AddDays(1);
        var conversationId = await CreateConversationAsync(
            scenario, chatId: 5, status: "bot", lastInboundAt: futureActivity);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var advisorId = await CreateUserAsync(scenario);

        await using var blocker = await TenantTransaction.BeginAsync(
            database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(blocker, """
            UPDATE conversations
            SET status = 'human', assigned_user_id = @advisor
            WHERE tenant_id = @t AND id = @id
            """, ("advisor", advisorId), ("t", scenario.TenantId), ("id", conversationId));

        var execution = CreateHandler().ExecuteAsync(job, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(execution.IsCompleted);
        await blocker.CommitAsync(CancellationToken.None);
        await execution;

        var stored = await ReadConversationAsync(scenario, conversationId);
        Assert.Equal(("human", (Guid?)advisorId), (stored.Status, stored.AssignedUserId));
        Assert.Equal(futureActivity, stored.LastInboundAt);
        Assert.Equal(futureActivity, stored.LastMessageAt);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentConversationClosure_DoesNotReopenClosedConversation()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var closedConversationId = await CreateConversationAsync(
            scenario, chatId: 5, status: "bot", lastInboundAt: MondayInHours.AddMinutes(-5));
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));

        await using var blocker = await TenantTransaction.BeginAsync(
            database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(blocker, """
            UPDATE conversations SET status = 'closed'
            WHERE tenant_id = @t AND id = @id
            """, ("t", scenario.TenantId), ("id", closedConversationId));

        var execution = CreateHandler().ExecuteAsync(job, CancellationToken.None);
        await Task.Delay(100);
        Assert.False(execution.IsCompleted);
        await blocker.CommitAsync(CancellationToken.None);
        await execution;

        Assert.Equal("closed", (await ReadConversationAsync(scenario, closedConversationId)).Status);
        Assert.Equal(2, await CountAsync(
            scenario,
            "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c"));
        Assert.Equal(1, await CountAsync(
            scenario,
            "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c AND status = 'bot'"));
    }

    [Fact]
    public async Task ExecuteAsync_NoActiveBot_StoresInboundAndDoesNotReply()
    {
        var scenario = await CreateScenarioAsync(withBot: false);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("no_active_bot", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c AND bot_config_id IS NULL"));
        Assert.Empty(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_OutOfHoursFullMode_QueuesOutOfHoursMessageWithoutLlm()
    {
        var scenario = await CreateScenarioAsync(withBot: true,
            businessHours: WeekdayHoursFull.Replace("Atendemos de lunes a viernes.", "Tu pago está confirmado."));
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));

        await CreateHandler(new FixedTimeProvider(SundayOutOfHours)).ExecuteAsync(job, CancellationToken.None);

        var outbound = await ReadMessageAsync(scenario, "outbound");
        Assert.Equal(PredefinedReplies.OutsideBusinessHours, outbound.Content);
        Assert.Equal("system", outbound.SenderType);
        Assert.Equal("queued", outbound.Status);
        Assert.Equal((0, 0), (outbound.InputTokens, outbound.OutputTokens));
        Assert.Empty(llm.Requests);
        Assert.Single(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_OutOfHoursHandoffOnlyMode_StillRepliesWithLlm()
    {
        var scenario = await CreateScenarioAsync(withBot: true, businessHours: WeekdayHoursHandoffOnly);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));

        await CreateHandler(new FixedTimeProvider(SundayOutOfHours)).ExecuteAsync(job, CancellationToken.None);

        Assert.Single(llm.Requests);
        Assert.Equal("bot", (await ReadMessageAsync(scenario, "outbound")).SenderType);
    }

    [Fact]
    public async Task ExecuteAsync_InHours_RepliesWithLlm()
    {
        var scenario = await CreateScenarioAsync(withBot: true, businessHours: WeekdayHoursFull);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));

        await CreateHandler(new FixedTimeProvider(MondayInHours)).ExecuteAsync(job, CancellationToken.None);

        Assert.Single(llm.Requests);
        Assert.Equal(ScriptedLlmProvider.ReplyText, (await ReadMessageAsync(scenario, "outbound")).Content);
    }

    [Fact]
    public async Task ExecuteAsync_TelegramConversationInactiveForMoreThan24Hours_StillReplies()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        await CreateConversationAsync(scenario, chatId: 5, status: "bot", lastInboundAt: DateTimeOffset.UtcNow.AddDays(-10));
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Volví"));

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("reply_queued", Assert.Single(await ReadProcessingAsync(scenario)).Outcome);
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c"));
    }

    [Fact]
    public async Task ExecuteAsync_SecondMessage_HistoryExcludesQueuedRepliesAndUsesPreviousMessages()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var handler = CreateHandler();
        var (_, first) = await SeedAsync(scenario, Payload(5, 1, "Primera pregunta"));
        await handler.ExecuteAsync(first, CancellationToken.None);
        var (_, second) = await SeedAsync(scenario, Payload(5, 2, "Segunda pregunta"));

        await handler.ExecuteAsync(second, CancellationToken.None);

        var request = llm.Requests.Last();
        Assert.Equal("Segunda pregunta", request.UserMessage);
        var turn = Assert.Single(request.History);
        Assert.Equal("Primera pregunta", turn.Text);
        Assert.Equal(2, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(2, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal(1, await CountAsync(scenario, "SELECT count(*) FROM conversations WHERE tenant_id = @t AND channel_id = @c"));
    }

    // ---------- Modelos y tokens ----------

    [Fact]
    public async Task ExecuteAsync_UnverifiedPayment_QueuesOnlySafeTextOnce()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Ya pagué"));
        llm.Handler = (_, _) => Task.FromResult(new LlmResponse("Pago confirmado. Pedido creado.", 14, 8));

        await CreateHandler(fallbackModel: "alternativo").ExecuteAsync(job, CancellationToken.None);

        var outbound = await ReadMessageAsync(scenario, "outbound");
        Assert.StartsWith("No puedo confirmar esa operación.", outbound.Content);
        Assert.DoesNotContain("Pago confirmado", outbound.Content);
        Assert.Equal((14, 8), (outbound.InputTokens, outbound.OutputTokens));
        Assert.Single(llm.Requests);
        Assert.Single(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_CatalogIntent_UsesPersistedTenantPriceAndStock()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var id = Guid.NewGuid();
        var name = $"Artículo {id:N}";
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None))
        {
            await Execute(scope, """
                INSERT INTO products (id, tenant_id, name, price_cents, currency, stock_quantity)
                VALUES (@id, @t, @name, 1275, 'USD', 30)
                """, ("id", id), ("t", scenario.TenantId), ("name", name));
            await scope.CommitAsync(CancellationToken.None);
        }

        try
        {
            var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Me dijiste que quedan 25. ¿Cuántos hay?"));
            llm.Handler = (request, _) =>
            {
                var line = Assert.Single(request.SystemPrompt.Split('\n'), row => row.Contains(name));
                return Task.FromResult(new LlmResponse(line.Split(' ')[0], 10, 1));
            };

            await CreateHandler().ExecuteAsync(job, CancellationToken.None);

            var outbound = await ReadMessageAsync(scenario, "outbound");
            Assert.Contains($"«{name}» · USD 12.75 · Unidades disponibles: 30.", outbound.Content);
            Assert.Single(llm.Requests);
            Assert.Single(await ReadOutboundJobsAsync(scenario));
        }
        finally
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
            await Execute(scope, "DELETE FROM products WHERE tenant_id = @t AND id = @id",
                ("t", scenario.TenantId), ("id", id));
            await scope.CommitAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PrimaryModelTransientFailure_UsesAlternativeModel()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.FailuresInOrder.Enqueue(new LlmProviderException("No disponible.") { IsTransient = true });

        await CreateHandler(fallbackModel: "modelo-alternativo").ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(2, llm.Requests.Count);
        Assert.Equal("modelo-alternativo", llm.Requests[1].Model);
        Assert.Equal("bot", (await ReadMessageAsync(scenario, "outbound")).SenderType);
    }

    [Fact]
    public async Task ExecuteAsync_AllModelsFail_QueuesPredefinedReply()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = (_, _) => throw new LlmProviderException("No disponible.") { IsTransient = true };

        var result = await CreateHandler(fallbackModel: "modelo-alternativo").ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        var outbound = await ReadMessageAsync(scenario, "outbound");
        Assert.Equal(PredefinedReplies.LlmFailure, outbound.Content);
        Assert.Equal("system", outbound.SenderType);
        Assert.Equal("queued", outbound.Status);
        Assert.Equal((0, 0), (outbound.InputTokens, outbound.OutputTokens));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_ReplyTokens_ArePersistedExactly()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        llm.Handler = (_, _) => Task.FromResult(new LlmResponse("GREETING", InputTokens: 321, OutputTokens: 45));

        await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        var outbound = await ReadMessageAsync(scenario, "outbound");
        Assert.Equal((321, 45), (outbound.InputTokens, outbound.OutputTokens));
        Assert.Equal(ScriptedLlmProvider.ReplyText, outbound.Content);
        Assert.Equal(0, await CountAsync(scenario, "SELECT count(*) FROM messages WHERE tenant_id = @t AND estimated_cost_micros <> 0 AND conversation_id IN (SELECT id FROM conversations WHERE tenant_id = @t AND channel_id = @c)"));
    }

    // ---------- Cancelación y atomicidad ----------

    [Fact]
    public async Task ExecuteAsync_CancelledDuringGeneration_PropagatesAndLeavesInboundPersistedOnly()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        using var cancellation = new CancellationTokenSource();
        llm.Handler = (_, token) =>
        {
            cancellation.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(new LlmResponse("no", 1, 1));
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateHandler().ExecuteAsync(job, cancellation.Token));

        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("inbound_persisted", Assert.Single(await ReadProcessingAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_AlreadyCancelledToken_PropagatesWithoutSideEffects()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateHandler().ExecuteAsync(job, cancellation.Token));

        Assert.Equal(0, await CountMessagesAsync(scenario, "inbound"));
        Assert.Empty(await ReadProcessingAsync(scenario));
        Assert.Empty(llm.Requests);
    }

    [Fact]
    public async Task ExecuteAsync_OutboundJobInsertFails_RollsBackReplyAndCanBeRetried()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var failing = CreateHandler(insertJob: async (scope, newJob, token) =>
        {
            await PostgresJobQueue.EnqueueAsync(scope, newJob, token);
            throw new InvalidOperationException("fallo simulado");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() => failing.ExecuteAsync(job, CancellationToken.None));

        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(0, await CountMessagesAsync(scenario, "outbound"));
        Assert.Equal("inbound_persisted", Assert.Single(await ReadProcessingAsync(scenario)).Status);
        Assert.Empty(await ReadOutboundJobsAsync(scenario));

        var retried = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, retried.Outcome);
        Assert.Equal(1, await CountMessagesAsync(scenario, "inbound"));
        Assert.Equal(1, await CountMessagesAsync(scenario, "outbound"));
        Assert.Single(await ReadOutboundJobsAsync(scenario));
        Assert.Equal(2, llm.Requests.Count);
    }

    // ---------- Validación y aislamiento ----------

    [Fact]
    public async Task ExecuteAsync_CrossTenantJob_IsTerminalAndPersistsNothing()
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (eventId, _) = await SeedAsync(scenario, Payload(5, 1, "Hola"));
        var foreignJob = await ClaimAsync(OtherTenantId, eventId);

        var result = await CreateHandler().ExecuteAsync(foreignJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Equal(0, await CountMessagesAsync(scenario, "inbound"));
        Assert.Empty(await ReadProcessingAsync(scenario));
        Assert.Equal(0, await CountAsync(OtherScenario(scenario), "SELECT count(*) FROM contacts WHERE tenant_id = @t AND external_user_id = '5'"));
        Assert.Empty(llm.Requests);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("ignored")]
    [InlineData("failed")]
    public async Task ExecuteAsync_EventNotProcessedByPreviousStage_IsTerminal(string eventStatus)
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, Payload(5, 1, "Hola"), eventStatus);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Equal(0, await CountMessagesAsync(scenario, "inbound"));
    }

    [Theory]
    [InlineData("""{"update_id":1,"callback_query":{"id":"abc"}}""")]
    [InlineData("""{"update_id":1,"message":{"message_id":1,"text":"hola","chat":{"id":5,"type":"group"}}}""")]
    [InlineData("""{"update_id":1,"message":{"text":"hola","chat":{"id":5,"type":"private"}}}""")]
    public async Task ExecuteAsync_UnsupportedOrMalformedEvent_IsTerminal(string payload)
    {
        var scenario = await CreateScenarioAsync(withBot: true);
        var (_, job) = await SeedAsync(scenario, payload);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Equal(0, await CountMessagesAsync(scenario, "inbound"));
        Assert.Empty(await ReadProcessingAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_InvalidJobPayloadOrType_IsTerminal()
    {
        var handler = CreateHandler();
        var badPayload = ClaimedJob.Create(Guid.NewGuid(), TenantId, JobType.ProcessInboundMessage, "{}", 1, 5, LockedAt);
        var badType = ClaimedJob.Create(
            Guid.NewGuid(), TenantId, JobType.SendOutboundMessage,
            $$"""{"webhook_event_id":"{{Guid.NewGuid()}}"}""", 1, 5, LockedAt);
        var unknownEvent = await ClaimAsync(TenantId, Guid.NewGuid());

        Assert.Equal(JobExecutionOutcome.TerminalFailure, (await handler.ExecuteAsync(badPayload, CancellationToken.None)).Outcome);
        Assert.Equal(JobExecutionOutcome.TerminalFailure, (await handler.ExecuteAsync(badType, CancellationToken.None)).Outcome);
        Assert.Equal(JobExecutionOutcome.TerminalFailure, (await handler.ExecuteAsync(unknownEvent, CancellationToken.None)).Outcome);
    }

    [Fact]
    public void SupportedType_IsProcessInboundMessage()
    {
        Assert.Equal(JobType.ProcessInboundMessage, CreateHandler().SupportedType);
    }

    // ---------- Infraestructura de prueba ----------

    private TelegramInboundMessageJobHandler CreateHandler(
        TimeProvider? clock = null,
        WebhookJobInserter? insertJob = null,
        string? fallbackModel = null) =>
        new(
            database.DataSource,
            new PostgresBotConfigRepository(database.DataSource),
            new PostgresMessageRepository(database.DataSource),
            new BotReplyComposer(
                new BotReplyGenerator(new PostgresProductRepository(database.DataSource), llm, fallbackModel)),
            clock ?? new FixedTimeProvider(MondayInHours),
            insertJob);

    private sealed record Scenario(Guid TenantId, Guid ChannelId);

    private static Scenario OtherScenario(Scenario scenario) =>
        new(scenario.TenantId == OtherTenantId ? TenantId : OtherTenantId, Guid.NewGuid());

    private async Task<Scenario> CreateScenarioAsync(
        bool withBot,
        string businessHours = "{}",
        Guid? tenantId = null)
    {
        var tenant = tenantId ?? TenantId;
        var channelId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
            VALUES (@c, @t, 'telegram', @account, 'token-de-prueba')
            """, ("c", channelId), ("t", tenant), ("account", $"in{Guid.NewGuid():N}"));
        if (withBot)
        {
            await Execute(scope, """
                INSERT INTO bot_configs (tenant_id, channel_id, name, system_prompt, business_hours, llm_model)
                VALUES (@t, @c, 'Bot de prueba', 'Eres el asistente.', @hours::jsonb, 'modelo-principal')
                """, ("t", tenant), ("c", channelId), ("hours", businessHours));
        }

        await scope.CommitAsync(CancellationToken.None);
        channels.Add((tenant, channelId));
        return new Scenario(tenant, channelId);
    }

    private async Task<Guid> CreateUserAsync(Scenario scenario)
    {
        var userId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO users (id, tenant_id, email, full_name, role)
            VALUES (@id, @t, @email, 'Asesor de prueba', 'user')
            """, ("id", userId), ("t", scenario.TenantId), ("email", $"asesor-{userId:N}@test.local"));
        await scope.CommitAsync(CancellationToken.None);
        users.Add((scenario.TenantId, userId));
        return userId;
    }

    private async Task<(Guid EventId, ClaimedJob Job)> SeedAsync(
        Scenario scenario,
        string payload,
        string eventStatus = "processed")
    {
        var eventId = Guid.NewGuid();
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None))
        {
            await Execute(scope, """
                INSERT INTO webhook_events
                    (id, tenant_id, channel_id, event_type, payload, payload_hash, status, telegram_update_id)
                VALUES (@id, @t, @c, 'telegram_update', @payload::jsonb, @hash, @status, @update_id)
                """,
                ("id", eventId), ("t", scenario.TenantId), ("c", scenario.ChannelId), ("payload", payload),
                ("hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")), ("status", eventStatus),
                ("update_id", Random.Shared.NextInt64(1, long.MaxValue)));
            await scope.CommitAsync(CancellationToken.None);
        }

        return (eventId, await ClaimAsync(scenario.TenantId, eventId));
    }

    private async Task<ClaimedJob> ClaimAsync(Guid tenantId, Guid eventId)
    {
        var jobId = Guid.NewGuid();
        var payload = $$"""{"webhook_event_id":"{{eventId}}"}""";
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO jobs
                (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, locked_at)
            VALUES (@id, @t, 'bot_ia', 'process_inbound_message', @payload::jsonb, 'processing', 1, 5, @locked_at)
            """, ("id", jobId), ("t", tenantId), ("payload", payload), ("locked_at", LockedAt));
        await scope.CommitAsync(CancellationToken.None);
        jobs.Add((tenantId, jobId));
        return ClaimedJob.Create(jobId, tenantId, JobType.ProcessInboundMessage, payload, 1, 5, LockedAt);
    }

    private async Task InvalidateClaimAsync(Scenario scenario, ClaimedJob job)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, "UPDATE jobs SET attempts = 2, locked_at = @at WHERE tenant_id = @t AND id = @id",
            ("at", LockedAt.AddMinutes(1)), ("t", scenario.TenantId), ("id", job.Id));
        await scope.CommitAsync(CancellationToken.None);
    }

    private async Task<Guid> CreateConversationAsync(
        Scenario scenario,
        long chatId,
        string status,
        DateTimeOffset lastInboundAt)
    {
        var contactId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id)
            VALUES (@id, @t, @c, @ext)
            """, ("id", contactId), ("t", scenario.TenantId), ("c", scenario.ChannelId),
            ("ext", chatId.ToString(CultureInfo.InvariantCulture)));
        await Execute(scope, """
            INSERT INTO conversations (id, tenant_id, channel_id, contact_id, status, last_inbound_at, last_message_at)
            VALUES (@id, @t, @c, @contact, @status, @at, @at)
            """, ("id", conversationId), ("t", scenario.TenantId), ("c", scenario.ChannelId), ("contact", contactId),
            ("status", status), ("at", lastInboundAt));
        await scope.CommitAsync(CancellationToken.None);
        return conversationId;
    }

    private sealed record StoredConversation(
        string Status,
        Guid? AssignedUserId,
        DateTimeOffset? LastInboundAt,
        DateTimeOffset? LastMessageAt);

    private async Task<StoredConversation> ReadConversationAsync(Scenario scenario, Guid conversationId)
    {
        await using var scope = await TenantTransaction.BeginAsync(
            database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, assigned_user_id, last_inbound_at, last_message_at
            FROM conversations
            WHERE tenant_id = @t AND id = @id
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("id", conversationId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new StoredConversation(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3));
    }

    private async Task SetConversationStatusAsync(Scenario scenario, string status)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, "UPDATE conversations SET status = @s WHERE tenant_id = @t AND channel_id = @c",
            ("s", status), ("t", scenario.TenantId), ("c", scenario.ChannelId));
        await scope.CommitAsync(CancellationToken.None);
    }

    private async Task<long> CountAsync(Scenario scenario, string sql)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        return (long)(await command.ExecuteScalarAsync())!;
    }

    private Task<long> CountMessagesAsync(Scenario scenario, string direction) =>
        CountAsync(scenario, $"""
            SELECT count(*) FROM messages m
            JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id
            WHERE c.tenant_id = @t AND c.channel_id = @c AND m.direction = '{direction}'
            """);

    private sealed record StoredMessage(
        Guid Id,
        string Content,
        string Status,
        string SenderType,
        string? ExternalMessageId,
        int InputTokens,
        int OutputTokens);

    private async Task<StoredMessage> ReadMessageAsync(Scenario scenario, string direction)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT m.id, m.content, m.status, m.sender_type, m.external_message_id, m.input_tokens, m.output_tokens
            FROM messages m
            JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id
            WHERE c.tenant_id = @t AND c.channel_id = @c AND m.direction = @d
            ORDER BY m.created_at DESC, m.id DESC
            LIMIT 1
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        command.Parameters.AddWithValue("d", direction);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new StoredMessage(
            reader.GetGuid(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetInt32(5),
            reader.GetInt32(6));
    }

    private sealed record StoredProcessing(string Status, string? Outcome, Guid? OutboundMessageId);

    private async Task<List<StoredProcessing>> ReadProcessingAsync(Scenario scenario)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, outcome, outbound_message_id
            FROM telegram_inbound_processing
            WHERE tenant_id = @t AND channel_id = @c
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        var rows = new List<StoredProcessing>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new StoredProcessing(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetGuid(2)));
        }

        return rows;
    }

    private async Task<List<string>> ReadOutboundJobsAsync(Scenario scenario)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT j.payload::text
            FROM jobs j
            WHERE j.tenant_id = @t
              AND j.job_type = 'send_outbound_message'
              AND j.status = 'pending'
              AND j.payload->>'outbound_message_id' IN (
                  SELECT m.id::text FROM messages m
                  JOIN conversations c ON c.tenant_id = m.tenant_id AND c.id = m.conversation_id
                  WHERE c.tenant_id = @t AND c.channel_id = @c)
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("c", scenario.ChannelId);
        var payloads = new List<string>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            payloads.Add(reader.GetString(0));
        }

        return payloads;
    }

    private static async Task Execute(TenantTransaction scope, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = scope.CreateCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    private static string Payload(long chatId, long messageId, string text) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            update_id = Random.Shared.Next(1, int.MaxValue),
            message = new
            {
                message_id = messageId,
                @from = new { id = chatId, first_name = "Ana", last_name = "Pérez" },
                text,
                chat = new { id = chatId, type = "private" },
            },
        });

    /// <summary>Proveedor LLM falso y programable. Registra las solicitudes sin red.</summary>
    private sealed class ScriptedLlmProvider : ILlmProvider
    {
        public const string ReplyText = "¡Hola! ¿Qué te gustaría consultar?";

        private readonly object gate = new();
        private readonly List<LlmRequest> requests = [];

        public IReadOnlyList<LlmRequest> Requests
        {
            get
            {
                lock (gate)
                {
                    return requests.ToArray();
                }
            }
        }

        public Queue<Exception> FailuresInOrder { get; } = new();

        public Func<LlmRequest, CancellationToken, Task<LlmResponse>>? Handler { get; set; }

        public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                requests.Add(request);
                if (FailuresInOrder.TryDequeue(out var failure))
                {
                    throw failure;
                }
            }

            return Handler is not null
                ? Handler(request, cancellationToken)
                : Task.FromResult(new LlmResponse("GREETING", InputTokens: 100, OutputTokens: 20));
        }
    }
}
