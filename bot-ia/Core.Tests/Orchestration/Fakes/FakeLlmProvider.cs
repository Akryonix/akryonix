using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Modelo de IA falso: devuelve siempre la misma respuesta y guarda las solicitudes.</summary>
public sealed class FakeLlmProvider : ILlmProvider
{
    public const string ReplyText = "Hola, ¿en qué te puedo ayudar?";

    public List<LlmRequest> Requests { get; } = [];

    public Exception? ExceptionToThrow { get; set; }

    public Task<LlmResponse> GenerateAsync(LlmRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);

        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }

        return Task.FromResult(new LlmResponse(ReplyText, InputTokens: 120, OutputTokens: 30));
    }
}
