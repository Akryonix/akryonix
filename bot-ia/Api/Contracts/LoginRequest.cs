namespace Akryonix.BotIa.Api.Contracts;

/// <summary>Inicio de sesión: <c>identifier</c> (correo) y contraseña; <c>email</c> se acepta como alias.</summary>
public sealed record LoginRequest(string? Identifier, string? Email, string? Password)
{
    public override string ToString() => "LoginRequest { }";
}
