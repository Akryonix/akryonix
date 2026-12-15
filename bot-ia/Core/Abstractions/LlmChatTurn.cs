namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>Un mensaje anterior de la conversación, tal como se envía a la IA como historial.</summary>
/// <param name="Role">Quién lo escribió.</param>
/// <param name="Text">Texto del mensaje.</param>
public sealed record LlmChatTurn(LlmChatRole Role, string Text);
