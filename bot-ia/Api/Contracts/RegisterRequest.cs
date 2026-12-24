namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Solicitud de registro. No acepta rol, verificación ni plan: los define el servidor.</summary>
public sealed record RegisterRequest(
    string? FirstName,
    string? LastName,
    string? FullName,
    string? BusinessName,
    string? Email,
    string? Phone,
    string? Country,
    string? Password)
{
    public override string ToString() => "RegisterRequest { }";
}
