namespace Akryonix.BotIa.Core.Auth;

/// <summary>Datos de registro aceptados del solicitante. No incluye rol, verificación ni plan.</summary>
public sealed record RegistrationRequest(
    string? Email,
    string? Password,
    string? FullName,
    string? BusinessName,
    string? Phone,
    string? Country)
{
    public override string ToString() => "RegistrationRequest { }";
}
