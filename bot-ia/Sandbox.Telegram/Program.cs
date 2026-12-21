using System.Globalization;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Contacts;
using Akryonix.BotIa.Infrastructure.Conversations;
using Akryonix.BotIa.Infrastructure.Llm;
using Akryonix.BotIa.Infrastructure.Messages;
using Akryonix.BotIa.Infrastructure.Telegram;
using Akryonix.BotIa.Sandbox.Telegram;
using Akryonix.BotIa.Sandbox.Telegram.Admin;
using Akryonix.BotIa.Sandbox.Telegram.Configuration;
using Akryonix.BotIa.Sandbox.Telegram.Telegram;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Npgsql;

// La raíz es la carpeta del ejecutable: así se lee appsettings.json aunque se ejecute
// "dotnet run --project" desde la raíz del repositorio.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Configuration.AddUserSecrets<Program>();

var configuration = builder.Configuration;
var connectionString = Required(configuration.GetConnectionString("Akryonix"), "ConnectionStrings:Akryonix");
var telegramToken = Required(configuration["Telegram:BotToken"], "Telegram:BotToken");
var geminiApiKey = Required(configuration["Gemini:ApiKey"], "Gemini:ApiKey");
var generationOptions = LlmGenerationOptions.Create(
    OptionalInt(
        configuration,
        "Gemini:AttemptTimeoutSeconds",
        LlmGenerationOptions.DefaultAttemptTimeoutSeconds),
    OptionalInt(
        configuration,
        "Gemini:GenerationBudgetSeconds",
        LlmGenerationOptions.DefaultGenerationBudgetSeconds));
var apiOptions = new SandboxApiOptions
{
    BaseUrl = new Uri(Required(configuration["Api:BaseUrl"], "Api:BaseUrl")),
    ApiKey = Required(configuration["Api:ApiKey"], "Api:ApiKey"),
    TenantId = RequiredGuid(configuration["Api:TenantId"], "Api:TenantId"),
    BotId = RequiredGuid(configuration["Api:BotId"], "Api:BotId"),
    ChannelId = RequiredGuid(configuration["Api:ChannelId"], "Api:ChannelId"),
};
var adminUserIds = ParseAdminUserIds(configuration);

await using var dataSource = NpgsqlDataSource.Create(connectionString);
using var telegramHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(40) };
using var geminiHttp = new HttpClient { BaseAddress = new Uri(GeminiLlmProvider.BaseAddress) };
using var apiHttp = new HttpClient();

var gemini = new GeminiLlmProvider(geminiHttp, new GeminiOptions { ApiKey = geminiApiKey });
var products = new PostgresProductRepository(dataSource);
var telegramBot = new TelegramBotClient(telegramHttp, telegramToken);
var messageSender = new TelegramMessageSender(
    dataSource,
    telegramHttp,
    new TelegramOptions { BotToken = telegramToken });
var generationObserver = new LlmGenerationConsoleObserver();
var receiver = new ChannelMessageReceiver(
    new PostgresContactRepository(dataSource),
    new InboundMessageProcessor(
        new PostgresBotConfigRepository(dataSource),
        new PostgresConversationRepository(dataSource),
        new PostgresMessageRepository(dataSource),
        messageSender,
        new BotReplyGenerator(
            products,
            gemini,
            configuration["Gemini:FallbackModel"],
            generationOptions,
            generationObserver,
            TimeProvider.System),
        TimeProvider.System,
        generationObserver));
var apiClient = new ConfigurationApiClient(apiHttp, apiOptions);
var configurator = new AdminConfigurator(apiClient, gemini);
var runner = new SandboxRunner(telegramBot, receiver, configurator, apiOptions, adminUserIds);

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};

await runner.RunAsync(cancellation.Token);

static string Required(string? value, string key) =>
    string.IsNullOrWhiteSpace(value)
        ? throw new InvalidOperationException($"Configure '{key}' mediante user-secrets o variables de entorno.")
        : value;

static Guid RequiredGuid(string? value, string key) =>
    Guid.TryParse(value, out var result)
        ? result
        : throw new InvalidOperationException($"'{key}' debe ser un UUID válido.");

static int OptionalInt(IConfiguration configuration, string key, int defaultValue)
{
    var value = configuration[key];
    if (string.IsNullOrWhiteSpace(value))
    {
        return defaultValue;
    }

    return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var result)
        ? result
        : throw new InvalidOperationException($"'{key}' debe ser un número entero válido.");
}

static IReadOnlySet<long> ParseAdminUserIds(IConfiguration configuration)
{
    var values = configuration.GetSection("Telegram:AdminUserIds").GetChildren()
        .Select(child => child.Value)
        .Where(value => !string.IsNullOrWhiteSpace(value))
        .Concat((configuration["Telegram:AdminUserIds"] ?? string.Empty)
            .Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    var ids = new HashSet<long>();
    foreach (var value in values)
    {
        if (!long.TryParse(value, out var id))
        {
            throw new InvalidOperationException("Telegram:AdminUserIds contiene un id inválido.");
        }

        ids.Add(id);
    }

    if (ids.Count == 0)
    {
        throw new InvalidOperationException("Configure al menos un id en Telegram:AdminUserIds.");
    }

    return ids;
}

public partial class Program;
