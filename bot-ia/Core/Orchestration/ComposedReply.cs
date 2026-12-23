using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Respuesta lista para persistir y quien la emite.</summary>
/// <param name="Text">Texto de la respuesta.</param>
/// <param name="SenderType"><c>bot</c> si la generó la IA; <c>system</c> si es una respuesta predefinida.</param>
/// <param name="LlmResponse">Respuesta del modelo con sus tokens; <c>null</c> si no se usó la IA.</param>
public sealed record ComposedReply(string Text, MessageSenderType SenderType, LlmResponse? LlmResponse);
