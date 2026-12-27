namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado de crear un desafío de vinculación.</summary>
public enum GoogleLinkChallengeStatus
{
    Created,
    SessionNotEligible,
    AlreadyLinked,
}
