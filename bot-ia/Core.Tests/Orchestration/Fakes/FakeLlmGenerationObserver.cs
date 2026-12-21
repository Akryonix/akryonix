using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Observador en memoria para comprobar eventos diagnósticos sanitizados.</summary>
public sealed class FakeLlmGenerationObserver : ILlmGenerationObserver
{
    public List<LlmGenerationEvent> Events { get; } = [];

    public Exception? ExceptionToThrow { get; set; }

    public void Observe(LlmGenerationEvent generationEvent)
    {
        if (ExceptionToThrow is not null)
        {
            throw ExceptionToThrow;
        }

        Events.Add(generationEvent);
    }
}
