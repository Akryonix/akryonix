namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Sesión emitida a quien se autentica: estado persistido, refresh token en claro (única entrega), la cuenta y
/// solo sus membresías elegibles.
/// </summary>
public sealed record AuthenticatedSession(
    SessionState State,
    string RefreshToken,
    DateTimeOffset RefreshExpiresAt,
    AuthAccount Account,
    IReadOnlyList<TenantMembership> EligibleMemberships)
{
    public override string ToString() => $"Sesión {State.SessionId}";
}
