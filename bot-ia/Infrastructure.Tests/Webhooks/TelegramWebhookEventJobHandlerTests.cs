using Akryonix.BotIa.Core.Jobs;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Webhooks;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TelegramWebhookEventJobHandlerTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;
    private static readonly DateTimeOffset LockedAt = new(2026, 12, 22, 12, 0, 0, TimeSpan.Zero);

    private readonly List<(Guid TenantId, Guid ChannelId)> channels = [];
    private readonly List<(Guid TenantId, Guid JobId)> standaloneJobs = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var (tenantId, jobId) in standaloneJobs)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await using var command = scope.CreateCommand("DELETE FROM jobs WHERE tenant_id = @t AND id = @id");
            command.Parameters.AddWithValue("t", tenantId);
            command.Parameters.AddWithValue("id", jobId);
            await command.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }

        foreach (var (tenantId, channelId) in channels)
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
            await using var deleteJobs = scope.CreateCommand("""
                DELETE FROM jobs
                WHERE tenant_id = @t
                  AND payload->>'webhook_event_id' IN (
                      SELECT id::text FROM webhook_events WHERE tenant_id = @t AND channel_id = @c)
                """);
            deleteJobs.Parameters.AddWithValue("t", tenantId);
            deleteJobs.Parameters.AddWithValue("c", channelId);
            await deleteJobs.ExecuteNonQueryAsync();

            await using var deleteChannel = scope.CreateCommand(
                "DELETE FROM channels WHERE tenant_id = @t AND id = @c");
            deleteChannel.Parameters.AddWithValue("t", tenantId);
            deleteChannel.Parameters.AddWithValue("c", channelId);
            await deleteChannel.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }
    }

    [Fact]
    public async Task ExecuteAsync_PrivateTextMessage_CreatesInboundJobAndProcessesEvent()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(("processed", 1), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_UnsupportedUpdate_IgnoresWithoutInboundJob()
    {
        var payload = """{"update_id":1,"callback_query":{"id":"abc"}}""";
        var (eventId, job) = await CreateEventAndClaimAsync(payload);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(("ignored", 0), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_MalformedSupportedMessage_IsTerminalAndLeavesEventPending()
    {
        var payload = """{"update_id":1,"message":{"text":"hola","chat":{"id":5,"type":"private"}}}""";
        var (eventId, job) = await CreateEventAndClaimAsync(payload);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Equal(("pending", 0), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_InvalidEventReference_IsTerminal()
    {
        var job = await CreateStandaloneClaimAsync(TenantId, Guid.NewGuid());

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
    }

    [Fact]
    public async Task ExecuteAsync_MalformedJobPayload_IsTerminal()
    {
        var job = ClaimedJob.Create(
            Guid.NewGuid(), TenantId, JobType.ProcessWebhookEvent, "{}", 1, 5, LockedAt);

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
    }

    [Fact]
    public async Task ExecuteAsync_RepeatedExecution_CreatesOneInboundJob()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());
        var handler = CreateHandler();

        Assert.Equal(JobExecutionOutcome.Completed,
            (await handler.ExecuteAsync(job, CancellationToken.None)).Outcome);
        Assert.Equal(JobExecutionOutcome.Completed,
            (await handler.ExecuteAsync(job, CancellationToken.None)).Outcome);

        Assert.Equal(("processed", 1), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_ConcurrentExecution_CreatesOneInboundJob()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());
        var handler = CreateHandler();

        var results = await Task.WhenAll(
            handler.ExecuteAsync(job, CancellationToken.None),
            handler.ExecuteAsync(job, CancellationToken.None));

        Assert.All(results, result => Assert.Equal(JobExecutionOutcome.Completed, result.Outcome));
        Assert.Equal(("processed", 1), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_ObsoleteClaim_ProducesNoSideEffects()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, TenantId, CancellationToken.None))
        {
            await using var command = scope.CreateCommand("""
                UPDATE jobs SET attempts = 2, locked_at = @new_locked_at
                WHERE tenant_id = @t AND id = @id
                """);
            command.Parameters.AddWithValue("new_locked_at", LockedAt.AddMinutes(1));
            command.Parameters.AddWithValue("t", TenantId);
            command.Parameters.AddWithValue("id", job.Id);
            await command.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }

        var result = await CreateHandler().ExecuteAsync(job, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.Completed, result.Outcome);
        Assert.Equal(("pending", 0), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_InboundInsertFails_RollsBackEventAndJob()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());
        var handler = CreateHandler(async (scope, inbound, token) =>
        {
            await PostgresJobQueue.EnqueueAsync(scope, inbound, token);
            throw new InvalidOperationException("fallo simulado");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            handler.ExecuteAsync(job, CancellationToken.None));

        Assert.Equal(("pending", 0), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_CrossTenantReference_IsTerminalAndIsolated()
    {
        var (eventId, _) = await CreateEventAndClaimAsync(SupportedPayload(), TenantId);
        var otherJob = await CreateStandaloneClaimAsync(OtherTenantId, eventId);

        var result = await CreateHandler().ExecuteAsync(otherJob, CancellationToken.None);

        Assert.Equal(JobExecutionOutcome.TerminalFailure, result.Outcome);
        Assert.Equal(("pending", 0), await ReadStateAsync(TenantId, eventId));
    }

    [Fact]
    public async Task ExecuteAsync_CancelledToken_PropagatesWithoutSideEffects()
    {
        var (eventId, job) = await CreateEventAndClaimAsync(SupportedPayload());
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateHandler().ExecuteAsync(job, cancellation.Token));

        Assert.Equal(("pending", 0), await ReadStateAsync(TenantId, eventId));
    }

    private TelegramWebhookEventJobHandler CreateHandler(WebhookJobInserter? insertJob = null) =>
        new(database.DataSource, TimeProvider.System, insertJob);

    private async Task<(Guid EventId, ClaimedJob Job)> CreateEventAndClaimAsync(
        string eventPayload,
        Guid? tenantId = null)
    {
        var selectedTenant = tenantId ?? TenantId;
        var channelId = await CreateChannelAsync(selectedTenant);
        var eventId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var jobPayload = $$"""{"webhook_event_id":"{{eventId}}"}""";

        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, selectedTenant, CancellationToken.None);
        await using (var insertEvent = scope.CreateCommand("""
            INSERT INTO webhook_events
                (id, tenant_id, channel_id, event_type, payload, payload_hash, telegram_update_id)
            VALUES (@id, @t, @c, 'telegram_update', @payload::jsonb, @hash, @update_id)
            """))
        {
            insertEvent.Parameters.AddWithValue("id", eventId);
            insertEvent.Parameters.AddWithValue("t", selectedTenant);
            insertEvent.Parameters.AddWithValue("c", channelId);
            insertEvent.Parameters.AddWithValue("payload", eventPayload);
            insertEvent.Parameters.AddWithValue("hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"));
            insertEvent.Parameters.AddWithValue("update_id", Random.Shared.Next(1, int.MaxValue));
            await insertEvent.ExecuteNonQueryAsync();
        }

        await InsertProcessingJobAsync(scope, jobId, selectedTenant, jobPayload);
        await scope.CommitAsync(CancellationToken.None);

        return (eventId, ClaimedJob.Create(
            jobId, selectedTenant, JobType.ProcessWebhookEvent, jobPayload, 1, 5, LockedAt));
    }

    private async Task<ClaimedJob> CreateStandaloneClaimAsync(Guid tenantId, Guid eventId)
    {
        var jobId = Guid.NewGuid();
        var payload = $$"""{"webhook_event_id":"{{eventId}}"}""";
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await InsertProcessingJobAsync(scope, jobId, tenantId, payload);
        await scope.CommitAsync(CancellationToken.None);
        standaloneJobs.Add((tenantId, jobId));
        return ClaimedJob.Create(jobId, tenantId, JobType.ProcessWebhookEvent, payload, 1, 5, LockedAt);
    }

    private static async Task InsertProcessingJobAsync(
        TenantTransaction scope,
        Guid jobId,
        Guid tenantId,
        string payload)
    {
        await using var command = scope.CreateCommand("""
            INSERT INTO jobs
                (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, locked_at)
            VALUES
                (@id, @t, 'bot_ia', 'process_webhook_event', @payload::jsonb,
                 'processing', 1, 5, @locked_at)
            """);
        command.Parameters.AddWithValue("id", jobId);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("payload", payload);
        command.Parameters.AddWithValue("locked_at", LockedAt);
        await command.ExecuteNonQueryAsync();
    }

    private async Task<Guid> CreateChannelAsync(Guid tenantId)
    {
        var channelId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            INSERT INTO channels
                (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
            VALUES (@id, @t, 'telegram', @account, 'token-de-prueba')
            """);
        command.Parameters.AddWithValue("id", channelId);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("account", $"wh{Guid.NewGuid():N}");
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
        channels.Add((tenantId, channelId));
        return channelId;
    }

    private async Task<(string Status, int InboundJobs)> ReadStateAsync(Guid tenantId, Guid eventId)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT e.status,
                   (SELECT count(*) FROM jobs
                    WHERE tenant_id = @t
                      AND job_type = 'process_inbound_message'
                      AND payload->>'webhook_event_id' = @event_id)
            FROM webhook_events e
            WHERE e.tenant_id = @t AND e.id = @event_id::uuid
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("event_id", eventId.ToString());
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), (int)reader.GetInt64(1));
    }

    private static string SupportedPayload() =>
        """{"update_id":1,"message":{"message_id":9,"text":"hola","chat":{"id":5,"type":"private"}}}""";
}
