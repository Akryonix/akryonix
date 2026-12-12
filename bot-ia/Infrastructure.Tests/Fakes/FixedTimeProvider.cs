namespace Akryonix.BotIa.Infrastructure.Tests.Fakes;

/// <summary>Reloj fijo para pruebas.</summary>
public sealed class FixedTimeProvider(DateTimeOffset utcNow) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => utcNow;
}
