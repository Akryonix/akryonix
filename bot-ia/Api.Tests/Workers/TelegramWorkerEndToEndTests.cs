using System.Net;
using Akryonix.BotIa.Api.Workers;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Core.Orchestration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Akryonix.BotIa.Api.Tests.Workers;

/// <summary>
/// Pruebas de extremo a extremo del worker de Telegram contra PostgreSQL local, con LLM y Telegram falsos.
/// Cada prueba crea sus propios tenants y los borra en cascada; no hay llamadas de red reales.
/// </summary>
[Trait("Category", "Integration")]
public class TelegramWorkerEndToEndTests : IAsyncLifetime
{
    private readonly WorkerHarness harness = new();

    public Task InitializeAsync() => harness.AcquireQueueLockAsync();

    public async Task DisposeAsync() => await harness.DisposeAsync();

    private static long NewUpdateId() => Random.Shared.NextInt64(1, long.MaxValue / 2);

    private record DeliveryRow(string Status, int AttemptCount, string? Reason, long? ProviderMessageId, DateTimeOffset? NextAttemptAt);

    private record JobRow(string Type, string Status, int Attempts, DateTimeOffset AvailableAt);

    private Task<List<DeliveryRow>> DeliveriesAsync(Guid tenantId) => harness.QueryAsync(
        tenantId,
        "SELECT status, attempt_count, reason_code, provider_message_id, next_attempt_at FROM telegram_outbound_deliveries WHERE tenant_id = @t",
        reader => new DeliveryRow(
            reader.GetString(0), reader.GetInt32(1), reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetInt64(3),
            reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4)));

    private Task<List<JobRow>> JobsAsync(Guid tenantId) => harness.QueryAsync(
        tenantId,
        "SELECT job_type, status, attempts, available_at FROM jobs WHERE tenant_id = @t ORDER BY created_at",
        reader => new JobRow(reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetFieldValue<DateTimeOffset>(3)));

    private Task<List<(string Direction, string Status, string Content)>> MessagesAsync(Guid tenantId) => harness.QueryAsync(
        tenantId,
        "SELECT direction, status, content FROM messages WHERE tenant_id = @t ORDER BY created_at, direction",
        reader => (reader.GetString(0), reader.GetString(1), reader.GetString(2)));

    private async Task WaitForSentAsync(Guid tenantId, int count = 1) =>
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenantId)).Count(d => d.Status == "sent") >= count,
            "una entrega enviada");

    private async Task<(Guid Tenant, TestChannel Channel)> NewPilotAsync(bool withBot = true)
    {
        var tenant = await harness.CreateTenantAsync();
        return (tenant, await harness.CreateChannelAsync(tenant, withBot));
    }

    // ---------- Configuración y alcance ----------

    [Fact]
    public async Task Worker_NotEnabled_IsNotHostedAndNeverClaimsJobs()
    {
        var (tenant, channel) = await NewPilotAsync();
        var configuration = harness.WorkerConfiguration(channel);
        configuration.Remove("Telegram:Worker:Enabled");
        var client = harness.StartHost(configuration);

        var response = await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await Task.Delay(1000);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(
            harness.LastFactory!.Services.GetServices<IHostedService>(),
            service => service is TelegramWorkerHostedService);
        var job = Assert.Single(await JobsAsync(tenant));
        Assert.Equal(("process_webhook_event", "pending", 0), (job.Type, job.Status, job.Attempts));
        Assert.Empty(harness.Transport.Requests);
    }

    [Fact]
    public async Task Startup_EnabledWithInvalidConfiguration_FailsClosed()
    {
        var (_, channel) = await NewPilotAsync();
        var configuration = harness.WorkerConfiguration(channel);
        configuration["Telegram:Worker:Credentials:0:BotToken"] = "token-sin-formato-secreto";

        var exception = Assert.ThrowsAny<Exception>(() => harness.StartHost(configuration));

        var message = exception.ToString();
        Assert.Contains("Telegram:Worker", message);
        Assert.DoesNotContain("token-sin-formato-secreto", message);
    }

    [Fact]
    public async Task Openapi_WithWorkerEnabled_IsIdenticalToDisabled()
    {
        var (_, channel) = await NewPilotAsync();
        var enabled = harness.StartHost(harness.WorkerConfiguration(channel));
        enabled.DefaultRequestHeaders.Add("X-Api-Key", CustomWebApplicationFactory.ApiKey);
        var disabledConfiguration = harness.WorkerConfiguration(channel);
        disabledConfiguration["Telegram:Worker:Enabled"] = "false";
        var disabled = harness.StartHost(disabledConfiguration);
        disabled.DefaultRequestHeaders.Add("X-Api-Key", CustomWebApplicationFactory.ApiKey);

        var withWorker = await enabled.GetStringAsync("/openapi/v1.json");
        var withoutWorker = await disabled.GetStringAsync("/openapi/v1.json");

        Assert.Equal(withoutWorker, withWorker);
    }

    // ---------- Flujo completo ----------

    [Fact]
    public async Task Flow_WebhookToSentDelivery_CompletesEveryStage()
    {
        var (tenant, channel) = await NewPilotAsync();
        var client = harness.StartHost(harness.WorkerConfiguration(channel));

        var response = await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WaitForSentAsync(tenant);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var delivery = Assert.Single(await DeliveriesAsync(tenant));
        Assert.Equal(("sent", 1), (delivery.Status, delivery.AttemptCount));
        Assert.NotNull(delivery.ProviderMessageId);
        var messages = await MessagesAsync(tenant);
        Assert.Contains(messages, m => m is ("inbound", "received", "Hola"));
        Assert.Contains(messages, m => m is ("outbound", "sent", ScriptedLlm.ReplyText));
        var request = Assert.Single(harness.Transport.Requests);
        Assert.Equal(channel.Token, request.BotToken);
        Assert.Equal(555, request.ChatId);
        Assert.Equal(ScriptedLlm.ReplyText, request.Text);
        Assert.Equal(["modelo-principal"], harness.Llm.Models);
        await WorkerHarness.Eventually(
            async () => (await JobsAsync(tenant)).All(job => job.Status == "completed") && (await JobsAsync(tenant)).Count == 3,
            "los tres jobs completados");
        Assert.Equal(
            ["process_inbound_message", "process_webhook_event", "send_outbound_message"],
            (await JobsAsync(tenant)).Select(job => job.Type).Order().ToArray());
    }

    [Fact]
    public async Task Flow_DuplicateWebhook_ProducesOneOutboundDelivery()
    {
        var (tenant, channel) = await NewPilotAsync();
        var client = harness.StartHost(harness.WorkerConfiguration(channel));
        var updateId = NewUpdateId();

        var first = await harness.PostUpdateAsync(client, channel, updateId, 555, "Hola");
        var second = await harness.PostUpdateAsync(client, channel, updateId, 555, "Hola");
        await WaitForSentAsync(tenant);
        await Task.Delay(500);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Single(await DeliveriesAsync(tenant));
        Assert.Single(harness.Transport.Requests);
        Assert.Single(await MessagesAsync(tenant), m => m.Direction == "outbound");
        Assert.Single(harness.Llm.Models);
    }

    [Fact]
    public async Task Flow_PrimaryModelFails_AlternativeModelAnswers()
    {
        var (tenant, channel) = await NewPilotAsync();
        harness.Llm.Then(_ => throw new LlmProviderException("falla temporal") { IsTransient = true });
        var configuration = harness.WorkerConfiguration(channel);
        configuration["Telegram:Worker:Llm:FallbackModel"] = "modelo-alterno";
        var client = harness.StartHost(configuration);

        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WaitForSentAsync(tenant);

        Assert.Equal(["modelo-principal", "modelo-alterno"], harness.Llm.Models);
        Assert.Equal(ScriptedLlm.ReplyText, Assert.Single(harness.Transport.Requests).Text);
    }

    [Fact]
    public async Task Flow_BothModelsFail_DeliversPredefinedReplyWithTwoCallsAtMost()
    {
        var (tenant, channel) = await NewPilotAsync();
        harness.Llm.Then(_ => throw new LlmProviderException("falla 1") { IsTransient = true });
        harness.Llm.Then(_ => throw new LlmProviderException("falla 2") { IsTransient = true });
        var configuration = harness.WorkerConfiguration(channel);
        configuration["Telegram:Worker:Llm:FallbackModel"] = "modelo-alterno";
        var client = harness.StartHost(configuration);

        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WaitForSentAsync(tenant);

        Assert.Equal(2, harness.Llm.Models.Count);
        Assert.Equal(PredefinedReplies.LlmFailure, Assert.Single(harness.Transport.Requests).Text);
        Assert.Contains(await MessagesAsync(tenant), m => m is ("outbound", "sent", var text) && text == PredefinedReplies.LlmFailure);
    }

    // ---------- Alcance del worker ----------

    [Fact]
    public async Task Worker_UnsupportedJobTypesAndNonPilotTenants_RemainUnclaimed()
    {
        var (tenant, channel) = await NewPilotAsync();
        var other = await harness.CreateTenantAsync();
        await harness.ExecuteAsync(tenant, """
            INSERT INTO jobs (tenant_id, product_code, job_type, payload, status)
            VALUES (@t, 'bot_ia', 'process_knowledge_document', '{}'::jsonb, 'pending')
            """);
        await harness.ExecuteAsync(other, """
            INSERT INTO jobs (tenant_id, product_code, job_type, payload, status)
            VALUES (@t, 'bot_ia', 'process_inbound_message', '{}'::jsonb, 'pending')
            """);
        var client = harness.StartHost(harness.WorkerConfiguration(channel));

        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WaitForSentAsync(tenant);
        await Task.Delay(500);

        var pilotJobs = await JobsAsync(tenant);
        Assert.Equal(("pending", 0), pilotJobs.Where(j => j.Type == "process_knowledge_document").Select(j => (j.Status, j.Attempts)).Single());
        var foreign = Assert.Single(await JobsAsync(other));
        Assert.Equal(("pending", 0), (foreign.Status, foreign.Attempts));
    }

    [Fact]
    public async Task Credentials_AreResolvedExactlyPerTenantAndChannel()
    {
        var (tenantA, channelA) = await NewPilotAsync();
        var (tenantB, channelB) = await NewPilotAsync();
        var unbound = (await harness.CreateChannelAsync(tenantA)) with { HasCredentials = false };
        var client = harness.StartHost(harness.WorkerConfiguration(channelA, channelB, unbound));

        await harness.PostUpdateAsync(client, channelA, NewUpdateId(), 111, "Hola A");
        await harness.PostUpdateAsync(client, channelB, NewUpdateId(), 222, "Hola B");
        await harness.PostUpdateAsync(client, unbound, NewUpdateId(), 333, "Hola sin credencial");
        await WaitForSentAsync(tenantB);
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenantA)).Count == 2 && (await DeliveriesAsync(tenantA)).All(d => d.Status != "pending" && d.Status != "sending"),
            "las entregas del tenant A concluidas");

        var requests = harness.Transport.Requests;
        Assert.Equal(2, requests.Count);
        Assert.Equal(channelA.Token, requests.Single(r => r.ChatId == 111).BotToken);
        Assert.Equal(channelB.Token, requests.Single(r => r.ChatId == 222).BotToken);
        Assert.DoesNotContain(requests, r => r.ChatId == 333);
        Assert.Contains((await DeliveriesAsync(tenantA)), d => d is { Status: "failed", Reason: "missing_credentials" });
    }

    // ---------- Reintentos, interrupciones y recuperación ----------

    [Fact]
    public async Task Retry_PersistedSchedule_IsRespectedUntilItIsDue()
    {
        var (tenant, channel) = await NewPilotAsync();
        harness.Transport.Then(_ => Task.FromResult(
            OutboundDeliveryResult.Retryable("retryable_rejection", 429, TimeSpan.FromMinutes(10))));
        var client = harness.StartHost(harness.WorkerConfiguration(channel));

        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)) is [{ Status: "pending", NextAttemptAt: not null }],
            "la entrega pendiente con reintento programado");
        var scheduled = (await DeliveriesAsync(tenant)).Single().NextAttemptAt!.Value;

        // El job se adelanta artificialmente, pero la programación persistida de la entrega manda.
        await harness.ExecuteAsync(tenant, "UPDATE jobs SET available_at = now() WHERE tenant_id = @t AND job_type = 'send_outbound_message'");
        await WorkerHarness.Eventually(
            async () => (await JobsAsync(tenant)).Any(j => j.Type == "send_outbound_message" && j.Attempts >= 2),
            "el job reclamado de nuevo");
        await Task.Delay(300);

        Assert.Single(harness.Transport.Requests);
        var delivery = Assert.Single(await DeliveriesAsync(tenant));
        Assert.Equal(("pending", scheduled), (delivery.Status, delivery.NextAttemptAt));
        Assert.Equal(1, delivery.AttemptCount);

        await harness.ExecuteAsync(tenant, """
            UPDATE telegram_outbound_deliveries SET next_attempt_at = now() - interval '1 minute' WHERE tenant_id = @t
            """);
        await harness.ExecuteAsync(tenant, "UPDATE jobs SET available_at = now() WHERE tenant_id = @t AND job_type = 'send_outbound_message'");
        await WaitForSentAsync(tenant);

        Assert.Equal(2, harness.Transport.Requests.Count);
    }

    [Fact]
    public async Task Shutdown_DuringSend_IsGracefulAndRecoveryNeverResendsUncertainDelivery()
    {
        var (tenant, channel) = await NewPilotAsync();
        var blocking = new ScriptedTelegramTransport();
        blocking.Then(ScriptedTelegramTransport.NeverResponds);
        var client = harness.StartHost(harness.WorkerConfiguration(channel), blocking);

        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)) is [{ Status: "sending" }],
            "la reserva en sending");

        var elapsed = await harness.StopLastHostAsync();

        Assert.True(elapsed < TimeSpan.FromSeconds(15), $"El apagado tardó {elapsed}.");
        Assert.Equal("sending", (await DeliveriesAsync(tenant)).Single().Status);
        Assert.Equal("processing", (await JobsAsync(tenant)).Single(j => j.Type == "send_outbound_message").Status);

        // Pasa el tiempo: la reclamación queda muy por encima del umbral de recuperación.
        await harness.ExecuteAsync(tenant, """
            UPDATE jobs SET locked_at = now() - interval '1 hour'
            WHERE tenant_id = @t AND job_type = 'send_outbound_message' AND status = 'processing'
            """);
        var second = new ScriptedTelegramTransport();
        harness.StartHost(harness.WorkerConfiguration(channel), second);
        await WorkerHarness.Eventually(
            async () => (await JobsAsync(tenant)).Any(j => j.Type == "send_outbound_message" && j.Status == "pending"),
            "el job recuperado");
        await harness.ExecuteAsync(tenant, "UPDATE jobs SET available_at = now() WHERE tenant_id = @t AND job_type = 'send_outbound_message'");
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)).Single().Status == "uncertain",
            "la entrega incierta");

        var delivery = (await DeliveriesAsync(tenant)).Single();
        Assert.Equal("interrupted_sending_reservation", delivery.Reason);
        Assert.Equal(1, delivery.AttemptCount);
        Assert.Empty(second.Requests);
    }

    [Fact]
    public async Task Recovery_ExhaustedJob_ReconcilesInterruptedDeliveryToUncertain()
    {
        var (tenant, channel) = await NewPilotAsync();
        var blocking = new ScriptedTelegramTransport();
        blocking.Then(ScriptedTelegramTransport.NeverResponds);
        var client = harness.StartHost(harness.WorkerConfiguration(channel), blocking);
        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)) is [{ Status: "sending" }],
            "la reserva en sending");
        await harness.StopLastHostAsync();

        await harness.ExecuteAsync(tenant, """
            UPDATE jobs SET locked_at = now() - interval '1 hour', attempts = max_attempts
            WHERE tenant_id = @t AND job_type = 'send_outbound_message' AND status = 'processing'
            """);
        var second = new ScriptedTelegramTransport();
        harness.StartHost(harness.WorkerConfiguration(channel), second);
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)).Single().Status == "uncertain",
            "la conciliación a incierta");

        var job = (await JobsAsync(tenant)).Single(j => j.Type == "send_outbound_message");
        Assert.Equal("failed", job.Status);
        var delivery = (await DeliveriesAsync(tenant)).Single();
        Assert.Equal(("interrupted_sending_reservation", 1), (delivery.Reason, delivery.AttemptCount));
        Assert.Empty(second.Requests);
    }

    [Fact]
    public async Task Recovery_StrandedPendingDeliveryWithExhaustedJob_IsFailedSafely()
    {
        var (tenant, channel) = await NewPilotAsync();
        harness.Transport.Then(_ => Task.FromResult(
            OutboundDeliveryResult.Retryable("retryable_rejection", 429, TimeSpan.FromMinutes(10))));
        var client = harness.StartHost(harness.WorkerConfiguration(channel));
        await harness.PostUpdateAsync(client, channel, NewUpdateId(), 555, "Hola");
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)) is [{ Status: "pending", NextAttemptAt: not null }],
            "la entrega pendiente con reintento programado");

        // Se agotan los intentos del job de envío sin que la entrega concluya.
        await harness.ExecuteAsync(tenant, """
            UPDATE jobs SET status = 'failed', locked_at = NULL
            WHERE tenant_id = @t AND job_type = 'send_outbound_message'
            """);
        await WorkerHarness.Eventually(
            async () => (await DeliveriesAsync(tenant)).Single().Status == "failed",
            "la entrega huérfana conciliada");

        var delivery = (await DeliveriesAsync(tenant)).Single();
        Assert.Equal(("failed", "retry_attempts_exhausted", 1), (delivery.Status, delivery.Reason, delivery.AttemptCount));
        Assert.Null(delivery.NextAttemptAt);
        Assert.Contains(await MessagesAsync(tenant), m => m is ("outbound", "failed", _));
        Assert.Single(harness.Transport.Requests);
    }
}
