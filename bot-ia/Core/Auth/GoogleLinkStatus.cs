namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado atómico de la vinculación en la base de datos.</summary>
public enum GoogleLinkStatus
{
    Linked,
    AccountNotEligible,
    CredentialChanged,
    SessionNotValid,
    ChallengeInvalid,
    EmailMismatch,
    Conflict,
}
