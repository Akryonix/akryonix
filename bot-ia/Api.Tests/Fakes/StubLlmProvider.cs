using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Api.Tests.Fakes;

/// <summary>Modelo de IA falso: responde un texto fijo y guarda la última solicitud.</summary>
public sealed class StubLlmProvider : ILlmProvider
{
    public const string ReplyText = "Tenemos pan integral a 1.50 USD.";

    public LlmRequest? LastRequest { get; private set; }

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        LastRequest = request;
        return Task.FromResult(new LlmResponse(ReplyText, InputTokens: 210, OutputTokens: 18));
    }
}
