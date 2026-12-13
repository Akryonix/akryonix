using System.Text.Json;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.BotConfigs;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>ConfiguraciÃ³n de bot expuesta por la API.</summary>
public sealed record BotResponse(
    Guid Id,
    Guid TenantId,
    Guid? ChannelId,
    string Name,
    string SystemPrompt,
    string Tone,
    string LlmProvider,
    string LlmModel,
    JsonElement EnabledTools,
    JsonElement BusinessHours,
    bool IsActive,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>Crea la respuesta desde el modelo de Core.</summary>
    public static BotResponse From(BotConfig bot) => new(
        bot.Id,
        bot.TenantId,
        bot.ChannelId,
        bot.Name,
        bot.SystemPrompt,
        bot.Tone,
        bot.LlmProvider,
        bot.LlmModel,
        Parse(BotConfigJsonMapper.SerializeEnabledTools(bot.EnabledTools)),
        Parse(BotConfigJsonMapper.SerializeBusinessHours(bot.BusinessHours)),
        bot.IsActive,
        bot.CreatedAt,
        bot.UpdatedAt);

    private static JsonElement Parse(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
