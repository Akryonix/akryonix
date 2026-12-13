namespace Akryonix.BotIa.Sandbox.Telegram.Configuration;

/// <summary>Ubicación y alcance fijo del sandbox en la API de configuración.</summary>
public sealed class SandboxApiOptions
{
    public required Uri BaseUrl { get; init; }

    public required string ApiKey { get; init; }

    public required Guid TenantId { get; init; }

    public required Guid BotId { get; init; }

    public required Guid ChannelId { get; init; }
}
