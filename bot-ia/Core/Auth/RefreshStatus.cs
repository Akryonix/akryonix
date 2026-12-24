namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado de intentar rotar un refresh token.</summary>
public enum RefreshStatus
{
    Rotated,
    Invalid,
    Replayed,
    Expired,
    Denied,
}
