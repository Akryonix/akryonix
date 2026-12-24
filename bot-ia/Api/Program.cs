using System.Text.Json;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Endpoints;
using Akryonix.BotIa.Api.Webhooks;
using Akryonix.BotIa.Api.Workers;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Llm;
using Akryonix.BotIa.Infrastructure.Webhooks;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
});

builder.Services.AddOpenApi();
// Orígenes del panel autorizados por CORS, separados por coma (Cors:AllowedOrigins o la
// variable de entorno Cors__AllowedOrigins). Por defecto, solo el panel local de Next.js.
var allowedOrigins = (builder.Configuration["Cors:AllowedOrigins"] ?? "http://localhost:3000")
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

builder.Services.AddCors(options =>
{
    options.AddPolicy("Panel", policy =>
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod());
});

builder.Services.AddSingleton(serviceProvider =>
{
    var configuration = serviceProvider.GetRequiredService<IConfiguration>();
    var connectionString = configuration.GetConnectionString("Akryonix");
    if (string.IsNullOrWhiteSpace(connectionString))
    {
        throw new InvalidOperationException(
            "Configure ConnectionStrings:Akryonix mediante user-secrets o variables de entorno.");
    }

    return NpgsqlDataSource.Create(connectionString);
});

// Autenticación propia (JWT + sesiones persistidas) y autorización por negocio.
builder.Services.AddAkryonixAuthentication();

builder.Services.AddScoped<IBotConfigRepository, PostgresBotConfigRepository>();
builder.Services.AddScoped<IBotConfigAdminRepository, PostgresBotConfigRepository>();
builder.Services.AddScoped<IProductRepository, PostgresProductRepository>();
builder.Services.AddScoped<IProductCatalogReader, PostgresProductRepository>();
builder.Services.AddScoped<BotReplyGenerator>();
builder.Services.AddSingleton(new GeminiOptions
{
    ApiKey = builder.Configuration["Gemini:ApiKey"] ?? string.Empty,
});
builder.Services.AddHttpClient<ILlmProvider, GeminiLlmProvider>(client =>
{
    client.BaseAddress = new Uri(GeminiLlmProvider.BaseAddress);
});

// Webhook de Telegram: deshabilitado por defecto (Telegram:Webhook:Enabled).
builder.Services.AddSingleton<TelegramWebhookAuthenticator>();
builder.Services.AddSingleton<ITelegramWebhookIngestor>(serviceProvider =>
    new PostgresTelegramWebhookIngestor(serviceProvider.GetRequiredService<NpgsqlDataSource>(), TimeProvider.System));

// Worker de Telegram: deshabilitado por defecto (Telegram:Worker:Enabled); no activa webhooks.
builder.Services.AddTelegramWorker();

var app = builder.Build();

app.UseCors("Panel");
app.UseMiddleware<AuthRequestLimitsMiddleware>();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();
app.MapOpenApi();
app.MapAuthEndpoints();
app.MapBotEndpoints();
app.MapProductEndpoints();
app.MapTelegramWebhookEndpoints();

app.Run();

public partial class Program;
