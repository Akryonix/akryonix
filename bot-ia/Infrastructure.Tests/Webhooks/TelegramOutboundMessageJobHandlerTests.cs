using System.Globalization;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

/// <summary>
/// Pruebas de integración del handler durable de entrega saliente por Telegram.
/// Usan PostgreSQL local y transporte falso: no hay llamadas de red reales.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TelegramOutboundMessageJobHandlerTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;
    private static readonly DateTimeOffset BaseTime = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset LockedAt = new(2026, 12, 22, 14, 59, 0, TimeSpan.Zero);

    private readonly List<(Guid TenantId, Guid ChannelId)> channels = [];
    private readonly List<(Guid TenantId, Guid JobId)> jobs = [];
    private readonly List<(Guid TenantId, Guid UserId)> users = [];
    private readonly ScriptedTokenResolver tokenResolver = new();
    private readonly ScriptedTransport transport = new();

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

    [Fact]
    public async Task ExecuteAsync_SuccessfulDelivery_PersistsProviderIdStatusTokensAndMonotonicActivity()
    {
        var scenario = await CreateOutboundScenarioAsync(
            chatId: 777,
            content: "Gracias por escribir.",
            inputTokens: 140,
            outputTokens: 25,
            estimatedCostMicros: 3100,
            lastMessageAt: BaseTime.AddMinutes(-5));
        var sentAt = BaseTime.AddMinutes(2);
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(54321));

        var result = await CreateHandler(sentAt).ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        var request = Assert.Single(transport.Requests);
        Assert.Equal(scenario.TenantId, request.Account.TenantId);
        Assert.Equal(scenario.ChannelId, request.Account.ChannelId);
        Assert.Equal(scenario.ExternalAccountId, request.Account.ExternalAccountId);
        Assert.Equal(777, request.ChatId);
        Assert.Equal("Gracias por escribir.", request.Text);

        var message = await ReadMessageAsync(scenario);
        Assert.Equal("sent", message.Status);
        Assert.Equal($"tg:{scenario.ChannelId:D}:777:54321", message.ExternalMessageId);
        Assert.Equal("Gracias por escribir.", message.Content);
        Assert.Equal((140, 25, 3100L), (message.InputTokens, message.OutputTokens, message.EstimatedCostMicros));

        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal(("sent", (long?)54321, 1), (delivery.Status, delivery.ProviderMessageId, delivery.AttemptCount));
        Assert.Null(delivery.ReasonCode);
        Assert.NotNull(delivery.CompletedAt);

        var conversation = await ReadConversationAsync(scenario);
        Assert.Equal("bot", conversation.Status);
        Assert.Null(conversation.AssignedUserId);
        Assert.Equal(sentAt, conversation.LastMessageAt);
    }

    [Fact]
    public async Task ExecuteAsync_OlderSendTime_DoesNotMoveLastMessageAtBackwards()
    {
        var futureActivity = BaseTime.AddHours(2);
        var scenario = await CreateOutboundScenarioAsync(lastMessageAt: futureActivity);
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(99));

        var result = await CreateHandler(BaseTime).ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(futureActivity, (await ReadConversationAsync(scenario)).LastMessageAt);
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedExecution_DoesNotResend()
    {
        var scenario = await CreateOutboundScenarioAsync();
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(100));
        var handler = CreateHandler();

        await handler.ExecuteAsync(scenario.Job, CancellationToken.None);
        var second = await handler.ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, second.Outcome);
        Assert.Single(transport.Requests);
        Assert.Equal("sent", Assert.Single(await ReadDeliveriesAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentExecution_SendsOnce()
    {
        var scenario = await CreateOutboundScenarioAsync();
        transport.Handler = async (_, _) =>
        {
            await Task.Delay(120);
            return OutboundDeliveryResult.ConfirmedSent(200);
        };

        var results = await Task.WhenAll(
            CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None),
            CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None),
            CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None));

        Assert.All(results, r => Assert.Equal(JobExecutionOutcome.Completed, r.Outcome));
        Assert.Single(transport.Requests);
        Assert.Equal("sent", Assert.Single(await ReadDeliveriesAsync(scenario)).Status);
        Assert.Equal("sent", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_ObsoleteClaim_ProducesNoDeliveryEffect()
    {
        var scenario = await CreateOutboundScenarioAsync();
        await ReclaimJobAsync(scenario, newAttempt: 2, LockedAt.AddMinutes(1));

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Empty(transport.Requests);
        Assert.Empty(await ReadDeliveriesAsync(scenario));
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_RecoveredUnfinishedSendingReservation_MarksUncertainWithoutResend()
    {
        var scenario = await CreateOutboundScenarioAsync();
        await SeedSendingDeliveryAsync(scenario, scenario.Job, BaseTime.AddMinutes(-2));
        var recoveredJob = await ReclaimJobAsync(scenario, newAttempt: 2, LockedAt.AddMinutes(5));

        var result = await CreateHandler().ExecuteAsync(recoveredJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("uncertain", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.InterruptedSendingReservation, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_SuccessfulHttpSendFollowedByDbFailure_RecoveryDoesNotResend()
    {
        var scenario = await CreateOutboundScenarioAsync();
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(777));
        var failingHandler = CreateHandler(
            beforeConfirmation: (_, _) => throw new InvalidOperationException("fallo de confirmación en BD"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failingHandler.ExecuteAsync(scenario.Job, CancellationToken.None));

        Assert.Single(transport.Requests);
        Assert.Equal("sending", Assert.Single(await ReadDeliveriesAsync(scenario)).Status);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);

        var recoveredJob = await ReclaimJobAsync(scenario, newAttempt: 2, LockedAt.AddMinutes(3));
        var recoveredResult = await CreateHandler().ExecuteAsync(recoveredJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, recoveredResult.Outcome);
        Assert.Single(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("uncertain", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.InterruptedSendingReservation, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
        Assert.Null((await ReadMessageAsync(scenario)).ExternalMessageId);
    }

    [Theory]
    [InlineData(OutboundDeliveryReason.TransportTimeout)]
    [InlineData(OutboundDeliveryReason.AmbiguousResponse)]
    public async Task ExecuteAsync_TimeoutOrAmbiguousResponse_MarksUncertainAndDoesNotResend(string reasonCode)
    {
        var scenario = await CreateOutboundScenarioAsync();
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.Ambiguous(reasonCode));

        var first = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);
        var second = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, first.Outcome);
        Assert.Equal(JobExecutionOutcome.TerminalFailure, second.Outcome);
        Assert.Single(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("uncertain", delivery.Status);
        Assert.Equal(reasonCode, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_RetryableFailureThenSuccess_PersistedScheduleCannotBeBypassed()
    {
        var scenario = await CreateOutboundScenarioAsync(maxAttempts: 3);
        transport.Handler = (_, _) => Task.FromResult(
            OutboundDeliveryResult.Retryable(OutboundDeliveryReason.RetryableRejection, 429, TimeSpan.FromSeconds(42)));

        var first = await CreateHandler(BaseTime).ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.RetryRequested, first.Outcome);
        Assert.Equal(BaseTime.AddSeconds(42), first.RetryAt);
        var pending = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal(("pending", 1), (pending.Status, pending.AttemptCount));
        Assert.Equal(OutboundDeliveryReason.RetryableRejection, pending.ReasonCode);
        Assert.Equal(429, pending.ProviderErrorCode);
        Assert.Equal(BaseTime.AddSeconds(42), pending.NextAttemptAt);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);

        var recoveredJob = await ReclaimJobAsync(scenario, newAttempt: 2, LockedAt.AddSeconds(10));
        var premature = await CreateHandler(BaseTime.AddSeconds(41)).ExecuteAsync(recoveredJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.RetryRequested, premature.Outcome);
        Assert.Equal(BaseTime.AddSeconds(42), premature.RetryAt);
        Assert.Single(transport.Requests);
        Assert.Equal(1, Assert.Single(await ReadDeliveriesAsync(scenario)).AttemptCount);

        var duplicateJob = await CreateJobAsync(scenario.TenantId, scenario.OutboundMessageId);
        var duplicate = await CreateHandler(BaseTime.AddSeconds(20)).ExecuteAsync(duplicateJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.RetryRequested, duplicate.Outcome);
        Assert.Equal(BaseTime.AddSeconds(42), duplicate.RetryAt);
        Assert.Single(transport.Requests);

        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(888));

        var second = await CreateHandler(BaseTime.AddSeconds(42)).ExecuteAsync(recoveredJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, second.Outcome);
        Assert.Equal(2, transport.Requests.Count);
        var sent = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal(("sent", (long?)888, 2), (sent.Status, sent.ProviderMessageId, sent.AttemptCount));
        Assert.Equal("sent", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_RetryableFailureOnFinalAttempt_MarksFailed()
    {
        var scenario = await CreateOutboundScenarioAsync(attempt: 3, maxAttempts: 3);
        transport.Handler = (_, _) => Task.FromResult(
            OutboundDeliveryResult.Retryable(OutboundDeliveryReason.RetryableRejection, 429, TimeSpan.FromSeconds(30)));

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("failed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.RetryAttemptsExhausted, delivery.ReasonCode);
        Assert.Equal(429, delivery.ProviderErrorCode);
        Assert.Equal("failed", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_TerminalRejection_MarksFailedWithoutRetry()
    {
        var scenario = await CreateOutboundScenarioAsync();
        transport.Handler = (_, _) => Task.FromResult(
            OutboundDeliveryResult.Permanent(OutboundDeliveryReason.PermanentRejection, 403));

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Single(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("failed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.PermanentRejection, delivery.ReasonCode);
        Assert.Equal(403, delivery.ProviderErrorCode);
        Assert.Equal("failed", (await ReadMessageAsync(scenario)).Status);
    }

    [Theory]
    [InlineData(null, OutboundDeliveryReason.MissingCredentials)]
    [InlineData("   ", OutboundDeliveryReason.MissingCredentials)]
    public async Task ExecuteAsync_MissingChannelCredentials_FailsWithoutCallingTransport(
        string? token,
        string expectedReason)
    {
        var scenario = await CreateOutboundScenarioAsync();
        tokenResolver.Tokens.Clear();
        if (token is not null)
        {
            tokenResolver.Tokens[scenario.ChannelId] = token;
        }

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("failed", delivery.Status);
        Assert.Equal(expectedReason, delivery.ReasonCode);
        Assert.Equal("failed", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_TokenResolverThrows_FailsAsInvalidCredentialsWithoutCallingTransport()
    {
        var scenario = await CreateOutboundScenarioAsync();
        tokenResolver.Throw = new InvalidOperationException("token inválido");

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("failed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.InvalidCredentials, delivery.ReasonCode);
    }

    [Fact]
    public async Task ExecuteAsync_UsesExactChannelCredentialsAcrossChannels()
    {
        var first = await CreateOutboundScenarioAsync(tenantId: TenantId);
        var second = await CreateOutboundScenarioAsync(tenantId: OtherTenantId);
        tokenResolver.Tokens[first.ChannelId] = "token-first";
        tokenResolver.Tokens[second.ChannelId] = "token-second";
        transport.Handler = (_, _) => Task.FromResult(OutboundDeliveryResult.ConfirmedSent(10));

        await CreateHandler().ExecuteAsync(first.Job, CancellationToken.None);
        await CreateHandler().ExecuteAsync(second.Job, CancellationToken.None);

        Assert.Equal(2, transport.Requests.Count);
        Assert.Equal("token-first", transport.Requests[0].BotToken);
        Assert.Equal(first.ChannelId, transport.Requests[0].Account.ChannelId);
        Assert.Equal("token-second", transport.Requests[1].BotToken);
        Assert.Equal(second.ChannelId, transport.Requests[1].Account.ChannelId);
    }

    [Fact]
    public async Task ExecuteAsync_CrossTenantJob_IsTerminalAndNeverSends()
    {
        var scenario = await CreateOutboundScenarioAsync(tenantId: TenantId);
        var foreignJob = await CreateJobAsync(OtherTenantId, scenario.OutboundMessageId);

        var result = await CreateHandler().ExecuteAsync(foreignJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Empty(transport.Requests);
        Assert.Empty(await ReadDeliveriesAsync(scenario));
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_CrossChannelMismatchInCanonicalProcessing_IsTerminalAndNeverSends()
    {
        var scenario = await CreateOutboundScenarioAsync();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            UPDATE contacts SET external_user_id = '999999'
            WHERE tenant_id = @t AND id = @contact
            """, ("t", scenario.TenantId), ("contact", scenario.ContactId));
        await scope.CommitAsync(CancellationToken.None);

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Empty(transport.Requests);
        Assert.Empty(await ReadDeliveriesAsync(scenario));
    }

    [Fact]
    public async Task ExecuteAsync_HumanAttendedConversation_SuppressesAndPreservesAdvisor()
    {
        var scenario = await CreateOutboundScenarioAsync();
        var advisorId = await CreateUserAsync(scenario.TenantId);
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None))
        {
            await Execute(scope, """
                UPDATE conversations
                SET status = 'human', assigned_user_id = @advisor
                WHERE tenant_id = @t AND id = @id
                """, ("advisor", advisorId), ("t", scenario.TenantId), ("id", scenario.ConversationId));
            await scope.CommitAsync(CancellationToken.None);
        }

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("suppressed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.ConversationHumanAttending, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
        var conversation = await ReadConversationAsync(scenario);
        Assert.Equal(("human", (Guid?)advisorId), (conversation.Status, conversation.AssignedUserId));
    }

    [Fact]
    public async Task ExecuteAsync_ClosedConversation_SuppressesWithoutSending()
    {
        var scenario = await CreateOutboundScenarioAsync();
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None))
        {
            await Execute(scope, """
                UPDATE conversations SET status = 'closed'
                WHERE tenant_id = @t AND id = @id
                """, ("t", scenario.TenantId), ("id", scenario.ConversationId));
            await scope.CommitAsync(CancellationToken.None);
        }

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("suppressed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.ConversationClosed, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_DisabledChannel_SuppressesWithoutSending()
    {
        var scenario = await CreateOutboundScenarioAsync(channelActive: false);

        var result = await CreateHandler().ExecuteAsync(scenario.Job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Empty(transport.Requests);
        var delivery = Assert.Single(await ReadDeliveriesAsync(scenario));
        Assert.Equal("suppressed", delivery.Status);
        Assert.Equal(OutboundDeliveryReason.ChannelInactive, delivery.ReasonCode);
        Assert.Equal("queued", (await ReadMessageAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_CallerCancelledDuringSend_PropagatesAndPreventsResendOnRecovery()
    {
        var scenario = await CreateOutboundScenarioAsync();
        using var cts = new CancellationTokenSource();
        transport.Handler = (_, token) =>
        {
            cts.Cancel();
            token.ThrowIfCancellationRequested();
            return Task.FromResult(OutboundDeliveryResult.ConfirmedSent(1));
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateHandler().ExecuteAsync(scenario.Job, cts.Token));

        Assert.Single(transport.Requests);
        Assert.Equal("sending", Assert.Single(await ReadDeliveriesAsync(scenario)).Status);

        var recoveredJob = await ReclaimJobAsync(scenario, newAttempt: 2, LockedAt.AddMinutes(2));
        var recovered = await CreateHandler().ExecuteAsync(recoveredJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, recovered.Outcome);
        Assert.Single(transport.Requests);
        Assert.Equal("uncertain", Assert.Single(await ReadDeliveriesAsync(scenario)).Status);
    }

    [Fact]
    public async Task ExecuteAsync_AlreadyCancelledCaller_PropagatesWithoutSideEffects()
    {
        var scenario = await CreateOutboundScenarioAsync();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateHandler().ExecuteAsync(scenario.Job, cts.Token));

        Assert.Empty(transport.Requests);
        Assert.Empty(await ReadDeliveriesAsync(scenario));
    }

    [Fact]
    public void SupportedType_IsSendOutboundMessage()
    {
        Assert.Equal(JobType.SendOutboundMessage, CreateHandler().SupportedType);
    }

    // ---------- Infraestructura de prueba ----------

    private TelegramOutboundMessageJobHandler CreateHandler(
        DateTimeOffset? now = null,
        Func<TenantTransaction, CancellationToken, Task>? beforeConfirmation = null) =>
        new(
            database.DataSource,
            tokenResolver,
            transport,
            new FixedTimeProvider(now ?? BaseTime),
            beforeConfirmation);

    private sealed record OutboundScenario(
        Guid TenantId,
        Guid ChannelId,
        string ExternalAccountId,
        Guid ContactId,
        Guid ConversationId,
        Guid InboundProcessingId,
        Guid OutboundMessageId,
        ClaimedJob Job);

    private async Task<OutboundScenario> CreateOutboundScenarioAsync(
        Guid? tenantId = null,
        long chatId = 555,
        string content = "Respuesta de prueba.",
        int inputTokens = 100,
        int outputTokens = 20,
        long estimatedCostMicros = 0,
        bool channelActive = true,
        DateTimeOffset? lastMessageAt = null,
        int attempt = 1,
        int maxAttempts = 5)
    {
        var tenant = tenantId ?? TenantId;
        var channelId = Guid.NewGuid();
        var externalAccountId = $"tg-out-{Guid.NewGuid():N}";
        var contactId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var inboundMessageId = Guid.NewGuid();
        var outboundMessageId = Guid.NewGuid();
        var processingId = Guid.NewGuid();
        var initialActivity = lastMessageAt ?? BaseTime.AddMinutes(-1);

        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token, is_active)
            VALUES (@c, @t, 'telegram', @account, 'placeholder-no-usado', @active)
            """, ("c", channelId), ("t", tenant), ("account", externalAccountId), ("active", channelActive));
        await Execute(scope, """
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id, full_name)
            VALUES (@id, @t, @c, @ext, 'Ana Pérez')
            """, ("id", contactId), ("t", tenant), ("c", channelId),
            ("ext", chatId.ToString(CultureInfo.InvariantCulture)));
        await Execute(scope, """
            INSERT INTO conversations (id, tenant_id, channel_id, contact_id, status, last_inbound_at, last_message_at)
            VALUES (@id, @t, @c, @contact, 'bot', @at, @at)
            """, ("id", conversationId), ("t", tenant), ("c", channelId), ("contact", contactId),
            ("at", initialActivity.ToUniversalTime()));
        await Execute(scope, """
            INSERT INTO webhook_events
                (id, tenant_id, channel_id, event_type, payload, payload_hash, status, telegram_update_id)
            VALUES (@id, @t, @c, 'telegram_update', '{"update_id":1}'::jsonb, @hash, 'processed', @update_id)
            """, ("id", eventId), ("t", tenant), ("c", channelId),
            ("hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")),
            ("update_id", Random.Shared.NextInt64(1, long.MaxValue)));
        await Execute(scope, """
            INSERT INTO messages
                (id, tenant_id, conversation_id, direction, sender_type, message_type, content, external_message_id, status, created_at)
            VALUES (@id, @t, @conv, 'inbound', 'contact', 'text', 'Hola', @ext, 'received', @at)
            """, ("id", inboundMessageId), ("t", tenant), ("conv", conversationId),
            ("ext", $"tg:{channelId:D}:{chatId}:1"), ("at", BaseTime.AddMinutes(-2).ToUniversalTime()));
        await Execute(scope, """
            INSERT INTO messages
                (id, tenant_id, conversation_id, direction, sender_type, message_type, content, status,
                 input_tokens, output_tokens, estimated_cost_micros, created_at)
            VALUES (@id, @t, @conv, 'outbound', 'bot', 'text', @content, 'queued',
                    @in_tok, @out_tok, @cost, @at)
            """, ("id", outboundMessageId), ("t", tenant), ("conv", conversationId), ("content", content),
            ("in_tok", inputTokens), ("out_tok", outputTokens), ("cost", estimatedCostMicros),
            ("at", BaseTime.AddMinutes(-1).ToUniversalTime()));
        await Execute(scope, """
            INSERT INTO telegram_inbound_processing
                (id, tenant_id, channel_id, webhook_event_id, telegram_chat_id, telegram_message_id,
                 contact_id, conversation_id, inbound_message_id, status, outcome, outbound_message_id, completed_at)
            VALUES (@id, @t, @c, @e, @chat, 1, @contact, @conv, @inbound, 'completed', 'reply_queued', @outbound, @at)
            """, ("id", processingId), ("t", tenant), ("c", channelId), ("e", eventId), ("chat", chatId),
            ("contact", contactId), ("conv", conversationId), ("inbound", inboundMessageId),
            ("outbound", outboundMessageId), ("at", BaseTime.AddMinutes(-1).ToUniversalTime()));
        await scope.CommitAsync(CancellationToken.None);

        channels.Add((tenant, channelId));
        tokenResolver.Tokens[channelId] = $"token-{channelId:N}";
        var job = await CreateJobAsync(tenant, outboundMessageId, attempt, maxAttempts);

        return new OutboundScenario(
            tenant, channelId, externalAccountId, contactId, conversationId, processingId, outboundMessageId, job);
    }

    private async Task<ClaimedJob> CreateJobAsync(
        Guid tenantId,
        Guid outboundMessageId,
        int attempt = 1,
        int maxAttempts = 5)
    {
        var jobId = Guid.NewGuid();
        var payload = $$"""{"outbound_message_id":"{{outboundMessageId}}"}""";
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO jobs
                (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, locked_at)
            VALUES (@id, @t, 'bot_ia', 'send_outbound_message', @payload::jsonb, 'processing', @attempt, @max, @locked_at)
            """, ("id", jobId), ("t", tenantId), ("payload", payload), ("attempt", attempt),
            ("max", maxAttempts), ("locked_at", LockedAt.ToUniversalTime()));
        await scope.CommitAsync(CancellationToken.None);
        jobs.Add((tenantId, jobId));
        return ClaimedJob.Create(jobId, tenantId, JobType.SendOutboundMessage, payload, attempt, maxAttempts, LockedAt);
    }

    private async Task<ClaimedJob> ReclaimJobAsync(
        OutboundScenario scenario,
        int newAttempt,
        DateTimeOffset newLockedAt)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            UPDATE jobs SET status = 'processing', attempts = @attempt, locked_at = @locked_at
            WHERE tenant_id = @t AND id = @id
            """, ("attempt", newAttempt), ("locked_at", newLockedAt.ToUniversalTime()),
            ("t", scenario.TenantId), ("id", scenario.Job.Id));
        await scope.CommitAsync(CancellationToken.None);
        return ClaimedJob.Create(
            scenario.Job.Id, scenario.TenantId, JobType.SendOutboundMessage,
            scenario.Job.PayloadJson, newAttempt, scenario.Job.MaxAttempts, newLockedAt);
    }

    private async Task SeedSendingDeliveryAsync(
        OutboundScenario scenario,
        ClaimedJob job,
        DateTimeOffset startedAt)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO telegram_outbound_deliveries
                (id, tenant_id, channel_id, contact_id, conversation_id, outbound_message_id,
                 inbound_processing_id, telegram_chat_id, status, attempt_count,
                 last_job_id, last_job_attempt, last_job_locked_at, sending_started_at)
            VALUES (@id, @t, @c, @contact, @conv, @outbound, @proc, 555, 'sending', 1,
                    @job_id, @attempt, @locked_at, @started_at)
            """, ("id", Guid.NewGuid()), ("t", scenario.TenantId), ("c", scenario.ChannelId),
            ("contact", scenario.ContactId), ("conv", scenario.ConversationId),
            ("outbound", scenario.OutboundMessageId), ("proc", scenario.InboundProcessingId),
            ("job_id", job.Id), ("attempt", job.Attempt), ("locked_at", job.LockedAt.ToUniversalTime()),
            ("started_at", startedAt.ToUniversalTime()));
        await scope.CommitAsync(CancellationToken.None);
    }

    private async Task<Guid> CreateUserAsync(Guid tenantId)
    {
        var userId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO users (id, tenant_id, email, full_name, role)
            VALUES (@id, @t, @email, 'Asesor de prueba', 'user')
            """, ("id", userId), ("t", tenantId), ("email", $"asesor-{userId:N}@test.local"));
        await scope.CommitAsync(CancellationToken.None);
        users.Add((tenantId, userId));
        return userId;
    }

    private sealed record StoredMessage(
        string Status,
        string? ExternalMessageId,
        string? Content,
        int InputTokens,
        int OutputTokens,
        long EstimatedCostMicros);

    private async Task<StoredMessage> ReadMessageAsync(OutboundScenario scenario)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, external_message_id, content, input_tokens, output_tokens, estimated_cost_micros
            FROM messages
            WHERE tenant_id = @t AND id = @id
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("id", scenario.OutboundMessageId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new StoredMessage(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetInt32(3),
            reader.GetInt32(4),
            reader.GetInt64(5));
    }

    private sealed record StoredDelivery(
        string Status,
        long? ProviderMessageId,
        int AttemptCount,
        string? ReasonCode,
        int? ProviderErrorCode,
        DateTimeOffset? NextAttemptAt,
        DateTimeOffset? CompletedAt);

    private async Task<List<StoredDelivery>> ReadDeliveriesAsync(OutboundScenario scenario)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, provider_message_id, attempt_count, reason_code, provider_error_code,
                   next_attempt_at, completed_at
            FROM telegram_outbound_deliveries
            WHERE tenant_id = @t AND outbound_message_id = @m
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("m", scenario.OutboundMessageId);
        var rows = new List<StoredDelivery>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(new StoredDelivery(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetInt64(1),
                reader.GetInt32(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetInt32(4),
                reader.IsDBNull(5) ? null : reader.GetFieldValue<DateTimeOffset>(5),
                reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6)));
        }

        return rows;
    }

    private sealed record StoredConversation(string Status, Guid? AssignedUserId, DateTimeOffset? LastMessageAt);

    private async Task<StoredConversation> ReadConversationAsync(OutboundScenario scenario)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, scenario.TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT status, assigned_user_id, last_message_at
            FROM conversations
            WHERE tenant_id = @t AND id = @id
            """);
        command.Parameters.AddWithValue("t", scenario.TenantId);
        command.Parameters.AddWithValue("id", scenario.ConversationId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new StoredConversation(
            reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2));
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

    private sealed class ScriptedTokenResolver : ITelegramBotTokenResolver
    {
        public Dictionary<Guid, string> Tokens { get; } = [];

        public Exception? Throw { get; set; }

        public Task<string?> ResolveBotTokenAsync(TelegramChannelAccount account, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Throw is not null)
            {
                throw Throw;
            }

            return Task.FromResult(Tokens.TryGetValue(account.ChannelId, out var token) ? token : null);
        }
    }

    private sealed class ScriptedTransport : ITelegramOutboundTransport
    {
        private readonly object gate = new();
        private readonly List<TelegramSendRequest> requests = [];

        public IReadOnlyList<TelegramSendRequest> Requests
        {
            get
            {
                lock (gate)
                {
                    return requests.ToArray();
                }
            }
        }

        public Func<TelegramSendRequest, CancellationToken, Task<OutboundDeliveryResult>>? Handler { get; set; }

        public Task<OutboundDeliveryResult> SendTextAsync(TelegramSendRequest request, CancellationToken cancellationToken)
        {
            lock (gate)
            {
                requests.Add(request);
            }

            return Handler is not null
                ? Handler(request, cancellationToken)
                : Task.FromResult(OutboundDeliveryResult.ConfirmedSent(100));
        }
    }
}
