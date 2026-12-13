namespace Akryonix.BotIa.Core.Abstractions;

/// <summary>
/// Datos que se envían al modelo de IA para generar una respuesta.
/// </summary>
/// <param name="Provider">Proveedor configurado en el bot (<c>llm_provider</c>), por ejemplo "gemini".</param>
/// <param name="Model">Modelo configurado en el bot (<c>llm_model</c>).</param>
/// <param name="SystemPrompt">Instrucciones del bot (<c>system_prompt</c>).</param>
/// <param name="Tone">Tono del bot (<c>tone</c>).</param>
/// <param name="UserMessage">Mensaje actual del cliente.</param>
public sealed record LlmRequest(
    string Provider,
    string Model,
    string SystemPrompt,
    string Tone,
    string UserMessage)
{
    /// <summary>
    /// Mensajes anteriores de la misma conversación, del más antiguo al más reciente, sin incluir
    /// <see cref="UserMessage"/>. Vacío si no hay historial.
    /// </summary>
    public IReadOnlyList<LlmChatTurn> History { get; init; } = [];
}
