namespace Akryonix.BotIa.Core.Auth;

/// <summary>Resultado de la rotación atómica de un refresh token.</summary>
public sealed record RefreshRotation(RefreshStatus Status, SessionState? Session, DateTimeOffset? ExpiresAt);
