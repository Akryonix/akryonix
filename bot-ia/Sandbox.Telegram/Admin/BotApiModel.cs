using System.Text.Json;

namespace Akryonix.BotIa.Sandbox.Telegram.Admin;

/// <summary>Configuración de bot leída desde la API.</summary>
public sealed record BotApiModel(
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
    bool IsActive);
