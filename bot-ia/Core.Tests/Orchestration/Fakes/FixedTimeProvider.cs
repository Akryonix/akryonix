namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Reloj fijo para pruebas: siempre devuelve la hora indicada.</summary>
public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = utcNow;

    public override DateTimeOffset GetUtcNow() => Now;
}
