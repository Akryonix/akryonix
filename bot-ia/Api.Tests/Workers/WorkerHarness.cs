using System.Net.Http.Headers;
using System.Text;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Akryonix.BotIa.Api.Tests.Workers;

/// <summary>LLM falso con guion: cada llamada consume la siguiente conducta y registra el modelo pedido.</summary>
public sealed class ScriptedLlm : ILlmProvider
{
    public const string ReplyText = "¡Hola! ¿Qué te gustaría consultar?";

    private readonly Queue<Func<LlmRequest, LlmResponse>> script = new();
    private readonly List<string> models = [];

    public IReadOnlyList<string> Models
    {
        get
        {
            lock (models)
            {
                return models.ToArray();
            }
        }
    }

    public void Then(Func<LlmRequest, LlmResponse> behavior)
    {
        lock (script)
        {
            script.Enqueue(behavior);
        }
    }

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        lock (models)
        {
            models.Add(request.Model);
        }

        Func<LlmRequest, LlmResponse>? behavior;
        lock (script)
        {
            script.TryDequeue(out behavior);
        }

        return Task.FromResult(behavior is null
            ? new LlmResponse("GREETING", InputTokens: 10, OutputTokens: 5)
            : behavior(request));
    }
}

/// <summary>Transporte de Telegram falso: registra solicitudes y aplica una conducta por llamada.</summary>
public sealed class ScriptedTelegramTransport : ITelegramOutboundTransport
{
    private readonly List<TelegramSendRequest> requests = [];
    private readonly Queue<Func<CancellationToken, Task<OutboundDeliveryResult>>> script = new();
    private long nextMessageId = 1000;

    public IReadOnlyList<TelegramSendRequest> Requests
    {
        get
        {
            lock (requests)
            {
                return requests.ToArray();
            }
        }
    }

    public void Then(Func<CancellationToken, Task<OutboundDeliveryResult>> behavior)
    {
        lock (script)
        {
            script.Enqueue(behavior);
        }
    }

    /// <summary>Simula un envío que nunca responde hasta que se cancela.</summary>
    public static Task<OutboundDeliveryResult> NeverResponds(CancellationToken cancellationToken) =>
        Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith<OutboundDeliveryResult>(
            _ => throw new OperationCanceledException(cancellationToken), TaskScheduler.Default);

    public Task<OutboundDeliveryResult> SendTextAsync(TelegramSendRequest request, CancellationToken cancellationToken)
    {
        lock (requests)
        {
            requests.Add(request);
        }

        Func<CancellationToken, Task<OutboundDeliveryResult>>? behavior;
        lock (script)
        {
            script.TryDequeue(out behavior);
        }

        return behavior is null
            ? Task.FromResult(OutboundDeliveryResult.ConfirmedSent(Interlocked.Increment(ref nextMessageId)))
            : behavior(cancellationToken);
    }
}

/// <summary>
/// Entorno de pruebas de extremo a extremo del worker: PostgreSQL local, tenants propios (borrados en cascada),
/// LLM y Telegram falsos. Mientras existe, retiene un candado de asesoría para que las pruebas de cola global
/// de otros proyectos no vean jobs elegibles ajenos.
/// </summary>
public sealed class WorkerHarness : IAsyncDisposable
{
    public const string WebhookSecret = "secreto_webhook-123";
    public const long QueueLockKey = 762_000_001;

    private const string DefaultConnectionString =
        "Host=localhost;Port=5433;Database=akryonix;Username=akryonix_api;Password=akryonix_api_dev";

    private readonly Dictionary<string, int> webhookIndexes = new(StringComparer.Ordinal);
    private readonly List<Guid> tenants = [];
    private readonly List<IAsyncDisposable> hosts = [];
    private NpgsqlConnection? lockConnection;

    /// <summary>Fábrica del último host iniciado, para inspeccionar sus servicios.</summary>
    public WebApplicationFactory<Program>? LastFactory { get; private set; }

    public NpgsqlDataSource DataSource { get; } =
        NpgsqlDataSource.Create(Environment.GetEnvironmentVariable("AKRYONIX_TEST_DB") ?? DefaultConnectionString);

    public ScriptedLlm Llm { get; } = new();

    public ScriptedTelegramTransport Transport { get; } = new();

    public async Task AcquireQueueLockAsync()
    {
        lockConnection = await DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(@key)", lockConnection);
        command.Parameters.AddWithValue("key", QueueLockKey);
        await command.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var host in hosts)
        {
            await host.DisposeAsync();
        }

        foreach (var tenantId in tenants)
        {
            await using var connection = await DataSource.OpenConnectionAsync();
            await using var command = new NpgsqlCommand("DELETE FROM tenants WHERE id = @id", connection);
            command.Parameters.AddWithValue("id", tenantId);
            await command.ExecuteNonQueryAsync();
        }

        if (lockConnection is not null)
        {
            await using var unlock = new NpgsqlCommand("SELECT pg_advisory_unlock(@key)", lockConnection);
            unlock.Parameters.AddWithValue("key", QueueLockKey);
            await unlock.ExecuteNonQueryAsync();
            await lockConnection.DisposeAsync();
        }

        await DataSource.DisposeAsync();
    }

    public async Task<Guid> CreateTenantAsync()
    {
        var id = Guid.NewGuid();
        await using var connection = await DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand(
            "INSERT INTO tenants (id, name, slug) VALUES (@id, @name, @slug)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("name", $"E2E worker {id:N}"[..40]);
        command.Parameters.AddWithValue("slug", $"e2e-{id:N}");
        await command.ExecuteNonQueryAsync();
        tenants.Add(id);
        return id;
    }

    /// <summary>Crea un canal de Telegram activo con su bot (modelo principal "modelo-principal").</summary>
    public async Task<TestChannel> CreateChannelAsync(Guid tenantId, bool withBot = true)
    {
        var channelId = Guid.NewGuid();
        var account = $"e2e{Guid.NewGuid():N}"[..20];
        await using var scope = await TenantTransaction.BeginAsync(DataSource, tenantId, CancellationToken.None);
        await Execute(scope, """
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
            VALUES (@c, @t, 'telegram', @a, 'placeholder-no-usado')
            """, ("c", channelId), ("t", tenantId), ("a", account));
        if (withBot)
        {
            await Execute(scope, """
                INSERT INTO bot_configs (tenant_id, channel_id, name, system_prompt, business_hours, llm_model)
                VALUES (@t, @c, 'Bot E2E', 'Eres el asistente.', '{}'::jsonb, 'modelo-principal')
                """, ("t", tenantId), ("c", channelId));
        }

        await scope.CommitAsync(CancellationToken.None);
        return new TestChannel(tenantId, channelId, account, $"{Random.Shared.Next(1_000_000, 9_999_999)}:TOKEN_{Guid.NewGuid():N}"[..30]);
    }

    /// <summary>Configuración mínima válida del worker para los canales indicados.</summary>
    public Dictionary<string, string?> WorkerConfiguration(params TestChannel[] channels) =>
        WorkerConfiguration(channels, channels.Select(channel => channel.TenantId).Distinct().ToArray());

    public Dictionary<string, string?> WorkerConfiguration(IReadOnlyList<TestChannel> credentials, IReadOnlyList<Guid> pilotTenants)
    {
        var values = new Dictionary<string, string?>
        {
            ["Telegram:Worker:Enabled"] = "true",
            ["Telegram:Worker:PollingDelayMilliseconds"] = "50",
            ["Telegram:Worker:FailureDelayMilliseconds"] = "50",
            ["Telegram:Worker:RecoveryIntervalMilliseconds"] = "200",
            ["Gemini:ApiKey"] = "clave-de-prueba",
            ["Telegram:Webhook:Enabled"] = "true",
        };

        for (var i = 0; i < pilotTenants.Count; i++)
        {
            values[$"Telegram:Worker:PilotTenants:{i}"] = pilotTenants[i].ToString();
        }

        var bound = 0;
        foreach (var channel in credentials.Where(channel => channel.HasCredentials))
        {
            values[$"Telegram:Worker:Credentials:{bound}:TenantId"] = channel.TenantId.ToString();
            values[$"Telegram:Worker:Credentials:{bound}:ChannelId"] = channel.ChannelId.ToString();
            values[$"Telegram:Worker:Credentials:{bound}:ExternalAccountId"] = channel.Account;
            values[$"Telegram:Worker:Credentials:{bound}:BotToken"] = channel.Token;
            bound++;
        }

        for (var i = 0; i < credentials.Count; i++)
        {
            webhookIndexes[credentials[i].Account] = i;
            values[$"Telegram:Webhook:Accounts:{i}:ExternalAccountId"] = credentials[i].Account;
            values[$"Telegram:Webhook:Accounts:{i}:Secret"] = WebhookSecret + i;
        }

        return values;
    }

    /// <summary>Inicia un host con la configuración dada; el LLM y Telegram son los falsos del entorno.</summary>
    public HttpClient StartHost(IDictionary<string, string?> configuration, ScriptedTelegramTransport? transport = null)
    {
        var factory = new CustomWebApplicationFactory().WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(configuration));
            builder.ConfigureTestServices(services =>
            {
                services.RemoveAll<ILlmProvider>();
                services.AddSingleton<ILlmProvider>(Llm);
                services.RemoveAll<ITelegramOutboundTransport>();
                services.AddSingleton<ITelegramOutboundTransport>(transport ?? Transport);
            });
        });
        hosts.Add(factory);
        LastFactory = factory;
        return factory.CreateClient();
    }

    /// <summary>Detiene (apagado ordenado) el último host iniciado y devuelve cuánto tardó.</summary>
    public async Task<TimeSpan> StopLastHostAsync()
    {
        var host = hosts[^1];
        hosts.RemoveAt(hosts.Count - 1);
        var started = DateTimeOffset.UtcNow;
        await host.DisposeAsync();
        return DateTimeOffset.UtcNow - started;
    }

    public async Task<HttpResponseMessage> PostUpdateAsync(
        HttpClient client, TestChannel channel, long updateId, long chatId, string text, int messageId = 1)
    {
        var index = webhookIndexes[channel.Account];
        var body = "{\"update_id\":" + updateId + ",\"message\":{\"message_id\":" + messageId + ",\"date\":1," +
                   "\"chat\":{\"id\":" + chatId + ",\"type\":\"private\"}," +
                   "\"from\":{\"id\":" + chatId + ",\"first_name\":\"Ana\"},\"text\":\"" + text + "\"}}";
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/webhooks/telegram/{channel.Account}")
        {
            Content = new StringContent(body, Encoding.UTF8, MediaTypeHeaderValue.Parse("application/json")),
        };
        request.Headers.Add("X-Telegram-Bot-Api-Secret-Token", WebhookSecret + index);
        return await client.SendAsync(request);
    }

    public async Task<List<T>> QueryAsync<T>(Guid tenantId, string sql, Func<NpgsqlDataReader, T> map, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantTransaction.BeginAsync(DataSource, tenantId, CancellationToken.None);
        await using var command = scope.CreateCommand(sql);
        command.Parameters.AddWithValue("t", tenantId);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<T>();
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rows.Add(map(reader));
        }

        return rows;
    }

    public async Task ExecuteAsync(Guid tenantId, string sql, params (string Name, object Value)[] parameters)
    {
        await using var scope = await TenantTransaction.BeginAsync(DataSource, tenantId, CancellationToken.None);
        await Execute(scope, sql, [("t", tenantId), .. parameters]);
        await scope.CommitAsync(CancellationToken.None);
    }

    public static async Task Eventually(Func<Task<bool>> condition, string description, int seconds = 30)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (DateTimeOffset.UtcNow < deadline)
        {
            if (await condition())
            {
                return;
            }

            await Task.Delay(50);
        }

        Assert.Fail($"Tiempo agotado esperando: {description}.");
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
}

/// <summary>Canal de prueba: <see cref="HasCredentials"/> indica si se enlaza un token en la configuración del worker.</summary>
public sealed record TestChannel(Guid TenantId, Guid ChannelId, string Account, string Token)
{
    public bool HasCredentials { get; init; } = true;
}
