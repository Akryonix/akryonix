namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Respuesta generada sin guardar una conversación.</summary>
public sealed record PreviewResponse(string Text, int InputTokens, int OutputTokens);
