using System.Text.Json;

namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Datos aceptados al crear o actualizar un bot.</summary>
public sealed record BotWriteRequest(
    Guid? ChannelId,
    string Name,
    string SystemPrompt,
    string Tone,
    string LlmProvider,
    string LlmModel,
    JsonElement EnabledTools,
    JsonElement BusinessHours,
    bool IsActive);
