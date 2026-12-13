using System.Text.Json;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Configuración completa propuesta por Gemini.</summary>
public sealed record ProposedBotConfig(
    Guid? ChannelId,
    string Name,
    string SystemPrompt,
    string Tone,
    string LlmProvider,
    string LlmModel,
    JsonElement EnabledTools,
    JsonElement BusinessHours,
    bool IsActive);
