namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Token de un solo uso recibido por correo (verificación).</summary>
public sealed record TokenRequest(string? Token)
{
    public override string ToString() => "TokenRequest { }";
}
