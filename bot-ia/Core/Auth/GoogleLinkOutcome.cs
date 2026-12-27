namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado de vincular Google desde una cuenta autenticada.</summary>
public enum GoogleLinkOutcome
{
    Linked,
    InvalidPassword,
    InvalidGoogleToken,
    EmailMismatch,
    Conflict,
    SessionNotValid,
}
