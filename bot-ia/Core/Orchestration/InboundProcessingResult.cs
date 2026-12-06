using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Resultado de procesar un mensaje entrante.
/// </summary>
/// <param name="Outcome">Qué decidió el orquestador.</param>
/// <param name="Conversation">La conversación ya guardada, con el mensaje y la respuesta registrados.</param>
/// <param name="ReplyText">Texto enviado al cliente, si se envió algo.</param>
/// <param name="HandoffAllowed">
/// Si en este momento se permite el traspaso a un humano según el horario
/// (<c>false</c> fuera de horario en modo <c>handoff_only</c>).
/// </param>
/// <param name="LlmResponse">Respuesta del modelo con su consumo de tokens, si se consultó.</param>
public sealed record InboundProcessingResult(
    InboundProcessingOutcome Outcome,
    Conversation Conversation,
    string? ReplyText = null,
    bool HandoffAllowed = false,
    LlmResponse? LlmResponse = null);
