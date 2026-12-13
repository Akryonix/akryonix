using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Api.Tests.Fakes;

/// <summary>Modelo de IA falso que siempre falla, como si Gemini devolviera un error.</summary>
public sealed class FailingLlmProvider : ILlmProvider
{
    public const string ErrorMessage = "Gemini devolvió HTTP 503 (Service Unavailable).";

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken) =>
        throw new LlmProviderException(ErrorMessage);
}
