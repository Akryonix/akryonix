using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Infrastructure.Tests.Fakes;

/// <summary>Modelo de IA falso que siempre devuelve la misma respuesta.</summary>
public sealed class FixedReplyLlmProvider : ILlmProvider
{
    public const string ReplyText = "Hola, ¿en qué te puedo ayudar?";

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new LlmResponse(ReplyText, InputTokens: 100, OutputTokens: 20));
}
