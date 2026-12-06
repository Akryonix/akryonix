namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Respuesta del modelo de IA y su consumo de tokens (para <c>messages</c> y <c>usage_daily</c>).
/// </summary>
public sealed record LlmResponse(string Text, int InputTokens, int OutputTokens);
