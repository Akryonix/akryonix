using System.Text.Json;
using Akryonix.BotIa.Api.Auth;
using Akryonix.BotIa.Api.Endpoints;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Orchestration;
using Akryonix.BotIa.Infrastructure.BotConfigs;
using Akryonix.BotIa.Infrastructure.Catalog;
using Akryonix.BotIa.Infrastructure.Llm;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
});

builder.Services.AddOpenApi();
builder.Services.AddCors(options =>
{
    options.AddPolicy("DevelopmentPanel", policy =>
        policy.WithOrigins("http://localhost:3000")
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

var app = builder.Build();

app.UseCors("DevelopmentPanel");
app.UseMiddleware<ApiKeyMiddleware>();
app.MapOpenApi();
app.MapBotEndpoints();
app.MapProductEndpoints();

app.Run();

public partial class Program;
