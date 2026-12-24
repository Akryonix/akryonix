namespace Akryonix.BotIa.Core.Auth;

/// <summary>Mensaje de correo de autenticación. El token en claro nunca se imprime.</summary>
public sealed record AuthEmailMessage(
    EmailAddress To,
    AccountTokenPurpose Purpose,
    string Token,
    DateTimeOffset ExpiresAt)
{
    public override string ToString() => $"AuthEmailMessage {{ Purpose = {Purpose} }}";
}
