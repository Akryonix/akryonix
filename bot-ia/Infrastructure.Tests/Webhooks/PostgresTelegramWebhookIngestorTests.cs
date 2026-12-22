using System.Text;
using Akryonix.BotIa.Core.Webhooks;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Jobs;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Akryonix.BotIa.Infrastructure.Webhooks;

namespace Akryonix.BotIa.Infrastructure.Tests.Webhooks;

/// <summary>
/// Pruebas de integración de la recepción de webhooks contra la base local de Docker.
/// Cada prueba crea sus canales de Telegram y, al terminar, borra sus jobs, eventos y canales.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresTelegramWebhookIngestorTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly Guid TenantId = SeedData.QuitoTenantId;
    private static readonly Guid OtherTenantId = SeedData.CaracasTenantId;

    private readonly List<(Guid TenantId, Guid ChannelId)> _channels = [];

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        foreach (var (tenantId, channelId) in _channels)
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

            // webhook_events se elimina en cascada con el canal.
            await using var deleteChannel = scope.CreateCommand("DELETE FROM channels WHERE tenant_id = @t AND id = @c");
            deleteChannel.Parameters.AddWithValue("t", tenantId);
            deleteChannel.Parameters.AddWithValue("c", channelId);
            await deleteChannel.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }
    }

    private PostgresTelegramWebhookIngestor CreateIngestor(WebhookJobInserter? insertJob = null) =>
        new(database.DataSource, TimeProvider.System, insertJob);

    private async Task<(string AccountId, Guid ChannelId)> CreateChannelAsync(Guid tenantId, bool isActive = true)
    {
        var accountId = $"wh{Guid.NewGuid():N}";
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            INSERT INTO channels (tenant_id, channel_type, external_account_id, encrypted_access_token, is_active)
            VALUES (@t, 'telegram', @account, 'token-de-prueba', @active)
            RETURNING id
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("account", accountId);
        command.Parameters.AddWithValue("active", isActive);
        var channelId = (Guid)(await command.ExecuteScalarAsync())!;
        await scope.CommitAsync(CancellationToken.None);
        _channels.Add((tenantId, channelId));
        return (accountId, channelId);
    }

    private static TelegramWebhookUpdate Update(string? text = null)
    {
        var body = $"{{\"update_id\":{Random.Shared.Next(1, int.MaxValue)},\"message\":{{\"text\":\"{text ?? Guid.NewGuid().ToString("N")}\"}}}}";
        return TelegramWebhookUpdate.Parse(Encoding.UTF8.GetBytes(body));
    }

    private async Task<(int Events, int Jobs)> CountAsync(Guid tenantId, Guid channelId)
    {
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT
              (SELECT count(*) FROM webhook_events WHERE tenant_id = @t AND channel_id = @c),
              (SELECT count(*) FROM jobs j WHERE j.tenant_id = @t AND j.payload->>'webhook_event_id' IN (
                  SELECT id::text FROM webhook_events WHERE tenant_id = @t AND channel_id = @c))
            """);
        command.Parameters.AddWithValue("t", tenantId);
        command.Parameters.AddWithValue("c", channelId);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        return ((int)reader.GetInt64(0), (int)reader.GetInt64(1));
    }

    [Fact]
    public async Task IngestAsync_NewEvent_PersistsEventAndOnePendingJobReferencingIt()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var update = Update("contenido-que-no-debe-estar-en-el-job");

        var outcome = await CreateIngestor().IngestAsync(account, update, CancellationToken.None);

        Assert.Equal(WebhookIngestionOutcome.Accepted, outcome);
        Assert.Equal((1, 1), await CountAsync(TenantId, channelId));

        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, TenantId, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            SELECT e.id::text, e.event_type, e.status, e.payload_hash, e.payload::text,
                   j.job_type, j.status, j.product_code, j.payload::text
            FROM webhook_events e
            JOIN jobs j ON j.tenant_id = e.tenant_id AND j.payload->>'webhook_event_id' = e.id::text
            WHERE e.tenant_id = @t AND e.channel_id = @c
            """);
        command.Parameters.AddWithValue("t", TenantId);
        command.Parameters.AddWithValue("c", channelId);
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        Assert.Equal("telegram_update", reader.GetString(1));
        Assert.Equal("pending", reader.GetString(2));
        Assert.Equal(update.PayloadHash, reader.GetString(3));
        Assert.Contains("contenido-que-no-debe-estar-en-el-job", reader.GetString(4));
        Assert.Equal("process_webhook_event", reader.GetString(5));
        Assert.Equal("pending", reader.GetString(6));
        Assert.Equal("bot_ia", reader.GetString(7));
        Assert.DoesNotContain("contenido-que-no-debe-estar-en-el-job", reader.GetString(8));
        Assert.Contains(reader.GetString(0), reader.GetString(8));
    }

    [Fact]
    public async Task IngestAsync_DuplicateBody_IsAcknowledgedWithoutAnotherEventOrJob()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var update = Update();
        var ingestor = CreateIngestor();

        Assert.Equal(WebhookIngestionOutcome.Accepted, await ingestor.IngestAsync(account, update, CancellationToken.None));
        Assert.Equal(WebhookIngestionOutcome.Duplicate, await ingestor.IngestAsync(account, update, CancellationToken.None));

        Assert.Equal((1, 1), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_ConcurrentDuplicateDeliveries_CreateExactlyOneEventAndJob()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var update = Update();
        var ingestor = CreateIngestor();

        var outcomes = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(_ => Task.Run(() => ingestor.IngestAsync(account, update, CancellationToken.None))));

        Assert.Equal(1, outcomes.Count(outcome => outcome == WebhookIngestionOutcome.Accepted));
        Assert.Equal(7, outcomes.Count(outcome => outcome == WebhookIngestionOutcome.Duplicate));
        Assert.Equal((1, 1), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_JobInsertionFailsAfterInsert_RollsBackEventAndJob()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var ingestor = CreateIngestor(async (scope, job, token) =>
        {
            await PostgresJobQueue.EnqueueAsync(scope, job, token);
            throw new InvalidOperationException("fallo simulado");
        });

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ingestor.IngestAsync(account, Update(), CancellationToken.None));

        Assert.Equal((0, 0), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_JobInsertionFailsBeforeInsert_RollsBackEvent()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var ingestor = CreateIngestor((_, _, _) => throw new InvalidOperationException("fallo simulado"));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ingestor.IngestAsync(account, Update(), CancellationToken.None));

        Assert.Equal((0, 0), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_RetryAfterRolledBackAttempt_PersistsNormally()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        var update = Update();
        var failing = CreateIngestor((_, _, _) => throw new InvalidOperationException("fallo simulado"));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            failing.IngestAsync(account, update, CancellationToken.None));

        var outcome = await CreateIngestor().IngestAsync(account, update, CancellationToken.None);

        Assert.Equal(WebhookIngestionOutcome.Accepted, outcome);
        Assert.Equal((1, 1), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_UnknownAccount_ReturnsChannelNotFound()
    {
        var outcome = await CreateIngestor().IngestAsync($"wh{Guid.NewGuid():N}", Update(), CancellationToken.None);

        Assert.Equal(WebhookIngestionOutcome.ChannelNotFound, outcome);
    }

    [Fact]
    public async Task IngestAsync_InactiveChannel_ReturnsChannelInactiveAndPersistsNothing()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId, isActive: false);

        var outcome = await CreateIngestor().IngestAsync(account, Update(), CancellationToken.None);

        Assert.Equal(WebhookIngestionOutcome.ChannelInactive, outcome);
        Assert.Equal((0, 0), await CountAsync(TenantId, channelId));
    }

    [Fact]
    public async Task IngestAsync_ChannelOfAnotherType_IsNotResolvedAsTelegram()
    {
        // Una cuenta de WhatsApp con el mismo identificador no debe aceptar webhooks de Telegram.
        var accountId = $"wh{Guid.NewGuid():N}";
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, TenantId, CancellationToken.None))
        {
            await using var command = scope.CreateCommand("""
                INSERT INTO channels (tenant_id, channel_type, external_account_id, encrypted_access_token)
                VALUES (@t, 'whatsapp', @account, 'token-de-prueba') RETURNING id
                """);
            command.Parameters.AddWithValue("t", TenantId);
            command.Parameters.AddWithValue("account", accountId);
            _channels.Add((TenantId, (Guid)(await command.ExecuteScalarAsync())!));
            await scope.CommitAsync(CancellationToken.None);
        }

        var outcome = await CreateIngestor().IngestAsync(accountId, Update(), CancellationToken.None);

        Assert.Equal(WebhookIngestionOutcome.ChannelNotFound, outcome);
    }

    [Fact]
    public async Task IngestAsync_TwoTenants_KeepEventsAndJobsIsolated()
    {
        var (accountA, channelA) = await CreateChannelAsync(TenantId);
        var (accountB, channelB) = await CreateChannelAsync(OtherTenantId);
        var update = Update();
        var ingestor = CreateIngestor();

        // El mismo cuerpo en dos tenants se guarda por separado: la deduplicación es por tenant y canal.
        Assert.Equal(WebhookIngestionOutcome.Accepted, await ingestor.IngestAsync(accountA, update, CancellationToken.None));
        Assert.Equal(WebhookIngestionOutcome.Accepted, await ingestor.IngestAsync(accountB, update, CancellationToken.None));

        Assert.Equal((1, 1), await CountAsync(TenantId, channelA));
        Assert.Equal((1, 1), await CountAsync(OtherTenantId, channelB));
        // Con el contexto de un tenant no se ve el canal ni los eventos del otro.
        Assert.Equal((0, 0), await CountAsync(TenantId, channelB));
        Assert.Equal((0, 0), await CountAsync(OtherTenantId, channelA));
    }

    [Fact]
    public async Task IngestAsync_CancelledToken_ThrowsAndPersistsNothing()
    {
        var (account, channelId) = await CreateChannelAsync(TenantId);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CreateIngestor().IngestAsync(account, Update(), cancellation.Token));

        Assert.Equal((0, 0), await CountAsync(TenantId, channelId));
    }
}
