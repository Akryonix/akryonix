using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Tests.Jobs;
using Akryonix.BotIa.Infrastructure.Webhooks;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

/// <summary>Pruebas de la conciliación de entregas salientes huérfanas, sobre tenants propios de cada prueba.</summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class TelegramOutboundDeliveryReconcilerTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 15, 0, 0, TimeSpan.Zero);

    private readonly List<IsolatedTenant> tenants = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var tenant in tenants)
        {
            await tenant.DeleteAsync(database.DataSource);
        }
    }

    private TelegramOutboundDeliveryReconciler Reconciler => new(database.DataSource);

    private sealed record Seeded(IsolatedTenant Tenant, Guid DeliveryId, Guid MessageId, Guid JobId);

    private async Task<Seeded> SeedAsync(
        string deliveryStatus,
        string jobStatus,
        int attemptCount = 1,
        int jobAttempts = 1,
        int maxAttempts = 5,
        DateTimeOffset? nextAttemptAt = null,
        IsolatedTenant? existingTenant = null)
    {
        var tenant = existingTenant ?? await IsolatedTenant.CreateAsync(database.DataSource);
        if (existingTenant is null)
        {
            tenants.Add(tenant);
        }

        var channelId = Guid.NewGuid();
        var contactId = Guid.NewGuid();
        var conversationId = Guid.NewGuid();
        var eventId = Guid.NewGuid();
        var inboundId = Guid.NewGuid();
        var outboundId = Guid.NewGuid();
        var processingId = Guid.NewGuid();
        var deliveryId = Guid.NewGuid();
        var jobId = Guid.NewGuid();
        var lockedAt = Now.AddMinutes(-10);

        await using var scope = await tenant.BeginAsync(database.DataSource);
        await Run(scope, """
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
            VALUES (@c, @t, 'telegram', @account, 'placeholder-no-usado')
            """, ("c", channelId), ("t", tenant.Id), ("account", $"rec-{Guid.NewGuid():N}"));
        await Run(scope, """
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id, full_name)
            VALUES (@id, @t, @c, '555', 'Ana')
            """, ("id", contactId), ("t", tenant.Id), ("c", channelId));
        await Run(scope, """
            INSERT INTO conversations (id, tenant_id, channel_id, contact_id, status, last_inbound_at, last_message_at)
            VALUES (@id, @t, @c, @contact, 'bot', @at, @at)
            """, ("id", conversationId), ("t", tenant.Id), ("c", channelId), ("contact", contactId), ("at", Now.AddMinutes(-20)));
        await Run(scope, """
            INSERT INTO webhook_events (id, tenant_id, channel_id, event_type, payload, payload_hash, status, telegram_update_id)
            VALUES (@id, @t, @c, 'telegram_update', '{"update_id":1}'::jsonb, @hash, 'processed', @u)
            """, ("id", eventId), ("t", tenant.Id), ("c", channelId),
            ("hash", Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N")), ("u", Random.Shared.NextInt64(1, long.MaxValue)));
        await Run(scope, """
            INSERT INTO messages (id, tenant_id, conversation_id, direction, sender_type, message_type, content, external_message_id, status, created_at)
            VALUES (@id, @t, @conv, 'inbound', 'contact', 'text', 'Hola', @ext, 'received', @at)
            """, ("id", inboundId), ("t", tenant.Id), ("conv", conversationId), ("ext", $"tg:{channelId:D}:555:1"), ("at", Now.AddMinutes(-19)));
        await Run(scope, """
            INSERT INTO messages (id, tenant_id, conversation_id, direction, sender_type, message_type, content, status, created_at)
            VALUES (@id, @t, @conv, 'outbound', 'bot', 'text', 'Respuesta', @status, @at)
            """, ("id", outboundId), ("t", tenant.Id), ("conv", conversationId),
            ("status", deliveryStatus == "sent" ? "sent" : "queued"), ("at", Now.AddMinutes(-18)));
        await Run(scope, """
            INSERT INTO telegram_inbound_processing
                (id, tenant_id, channel_id, webhook_event_id, telegram_chat_id, telegram_message_id,
                 contact_id, conversation_id, inbound_message_id, status, outcome, outbound_message_id, completed_at)
            VALUES (@id, @t, @c, @e, 555, 1, @contact, @conv, @inbound, 'completed', 'reply_queued', @outbound, @at)
            """, ("id", processingId), ("t", tenant.Id), ("c", channelId), ("e", eventId), ("contact", contactId),
            ("conv", conversationId), ("inbound", inboundId), ("outbound", outboundId), ("at", Now.AddMinutes(-18)));

        var jobLocked = jobStatus == "processing" ? (object)Now.AddSeconds(-5) : lockedAt;
        await Run(scope, """
            INSERT INTO jobs (id, tenant_id, product_code, job_type, payload, status, attempts, max_attempts, locked_at, available_at)
            VALUES (@id, @t, 'bot_ia', 'send_outbound_message', @payload::jsonb, @status, @attempts, @max,
                    CASE WHEN @status = 'processing' THEN @locked ELSE NULL END, @available)
            """, ("id", jobId), ("t", tenant.Id), ("payload", $$"""{"outbound_message_id":"{{outboundId}}"}"""),
            ("status", jobStatus), ("attempts", jobAttempts), ("max", maxAttempts), ("locked", jobLocked),
            ("available", Now.AddMinutes(-30)));

        var sent = deliveryStatus == "sent";
        await Run(scope, """
            INSERT INTO telegram_outbound_deliveries
                (id, tenant_id, channel_id, contact_id, conversation_id, outbound_message_id,
                 inbound_processing_id, telegram_chat_id, status, attempt_count,
                 provider_message_id, next_attempt_at, completed_at, sending_started_at,
                 last_job_id, last_job_attempt, last_job_locked_at)
            VALUES (@id, @t, @c, @contact, @conv, @outbound, @proc, 555, @status, @count,
                    @provider, @next, @completed, @started, @job, @job_attempt, @job_locked)
            """, ("id", deliveryId), ("t", tenant.Id), ("c", channelId), ("contact", contactId),
            ("conv", conversationId), ("outbound", outboundId), ("proc", processingId), ("status", deliveryStatus),
            ("count", attemptCount),
            ("provider", sent ? 99L : DBNull.Value), ("next", nextAttemptAt is { } n ? n : DBNull.Value),
            ("completed", sent ? Now.AddMinutes(-9) : DBNull.Value),
            ("started", deliveryStatus == "sending" ? lockedAt : DBNull.Value),
            ("job", deliveryStatus == "sending" ? jobId : DBNull.Value),
            ("job_attempt", deliveryStatus == "sending" ? jobAttempts : DBNull.Value),
            ("job_locked", deliveryStatus == "sending" ? lockedAt : DBNull.Value));
        await scope.CommitAsync(CancellationToken.None);
        return new Seeded(tenant, deliveryId, outboundId, jobId);
    }

    private async Task<(string Status, int Count, string? Reason, DateTimeOffset? Next, string MessageStatus)> ReadAsync(Seeded seeded)
    {
        await using var scope = await seeded.Tenant.BeginAsync(database.DataSource);
        await using var command = scope.CreateCommand("""
            SELECT d.status, d.attempt_count, d.reason_code, d.next_attempt_at, m.status
            FROM telegram_outbound_deliveries d
            JOIN messages m ON m.tenant_id = d.tenant_id AND m.id = d.outbound_message_id
            WHERE d.tenant_id = @t AND d.id = @id
            """);
        command.Parameters.AddWithValue("t", seeded.Tenant.Id);
        command.Parameters.AddWithValue("id", seeded.DeliveryId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return (reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3), reader.GetString(4));
    }

    private static async Task Run(TenantTransaction scope, string sql, params (string Name, object Value)[] parameters)
    {
        await using var command = scope.CreateCommand(sql);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        await command.ExecuteNonQueryAsync();
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("completed")]
    public async Task ReconcileAsync_SendingWithTerminalJob_BecomesUncertainWithoutResending(string jobStatus)
    {
        var seeded = await SeedAsync("sending", jobStatus, attemptCount: 2, jobAttempts: 2);

        var result = await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(new TelegramReconciliationResult(1, 0), result);
        var delivery = await ReadAsync(seeded);
        Assert.Equal("uncertain", delivery.Status);
        Assert.Equal("interrupted_sending_reservation", delivery.Reason);
        Assert.Equal(2, delivery.Count); // los intentos nunca se reinician
        Assert.Equal("queued", delivery.MessageStatus); // no se declara enviado ni fallido
    }

    [Theory]
    [InlineData("processing")]
    [InlineData("pending")]
    public async Task ReconcileAsync_SendingWithLiveJob_IsLeftAlone(string jobStatus)
    {
        var seeded = await SeedAsync("sending", jobStatus);

        var result = await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(new TelegramReconciliationResult(0, 0), result);
        Assert.Equal("sending", (await ReadAsync(seeded)).Status);
    }

    [Fact]
    public async Task ReconcileAsync_SentDelivery_IsPreserved()
    {
        var seeded = await SeedAsync("sent", "completed");

        var result = await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(0, result.Total);
        var delivery = await ReadAsync(seeded);
        Assert.Equal(("sent", "sent"), (delivery.Status, delivery.MessageStatus));
    }

    [Fact]
    public async Task ReconcileAsync_PendingWithExhaustedJob_FailsDeliveryAndMessage()
    {
        var seeded = await SeedAsync(
            "pending", "failed", attemptCount: 5, jobAttempts: 5, nextAttemptAt: Now.AddMinutes(10));

        var result = await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(new TelegramReconciliationResult(0, 1), result);
        var delivery = await ReadAsync(seeded);
        Assert.Equal(("failed", "retry_attempts_exhausted", 5), (delivery.Status, delivery.Reason, delivery.Count));
        Assert.Null(delivery.Next);
        Assert.Equal("failed", delivery.MessageStatus);
    }

    [Theory]
    [InlineData("pending")]
    [InlineData("processing")]
    public async Task ReconcileAsync_PendingWithActiveJob_KeepsRetrySchedule(string jobStatus)
    {
        var next = Now.AddMinutes(10);
        var seeded = await SeedAsync("pending", jobStatus, attemptCount: 1, nextAttemptAt: next);

        var result = await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(0, result.Total);
        var delivery = await ReadAsync(seeded);
        Assert.Equal("pending", delivery.Status);
        Assert.Equal(next, delivery.Next);
        Assert.Equal(1, delivery.Count);
    }

    [Fact]
    public async Task ReconcileAsync_OtherTenant_IsNeverTouched()
    {
        var mine = await SeedAsync("sending", "failed");
        var theirs = await SeedAsync("sending", "failed");

        var result = await Reconciler.ReconcileAsync(mine.Tenant.Id, Now, CancellationToken.None);

        Assert.Equal(1, result.Total);
        Assert.Equal("uncertain", (await ReadAsync(mine)).Status);
        Assert.Equal("sending", (await ReadAsync(theirs)).Status);
    }

    [Fact]
    public async Task ReconcileAsync_RunTwice_IsIdempotent()
    {
        var seeded = await SeedAsync("sending", "failed");

        Assert.Equal(1, (await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now, CancellationToken.None)).Total);
        Assert.Equal(0, (await Reconciler.ReconcileAsync(seeded.Tenant.Id, Now.AddMinutes(1), CancellationToken.None)).Total);
        Assert.Equal("uncertain", (await ReadAsync(seeded)).Status);
    }

    [Fact]
    public async Task ReconcileAsync_EmptyTenant_Throws() =>
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Reconciler.ReconcileAsync(Guid.Empty, Now, CancellationToken.None));
}
