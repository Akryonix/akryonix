using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Core.Auth;

/// <summary>
/// Inicio de sesión y vinculación con Google (política del piloto, <c>ACR-DEC-014</c>): solo cuentas ya vinculadas
/// pueden iniciar sesión; nunca se crean cuentas, negocios ni membresías, ni se vincula por coincidencia de
/// correo. La vinculación exige sesión vigente, contraseña actual y correos verificados e iguales.
/// El instante se recibe como parámetro.
/// </summary>
public sealed class GoogleAuthService(
    IGoogleIdTokenValidator validator,
    IGoogleIdentityStore store,
    IAuthAccountRepository accounts,
    IAccountPasswordHasher hasher,
    AuthenticationService authentication,
    AuthenticationOptions options)
{
    public static readonly TimeSpan ChallengeLifetime = TimeSpan.FromMinutes(5);

    /// <summary>Crea un desafío de inicio de sesión (identificador opaco y nonce).</summary>
    public async Task<GoogleChallenge> CreateLoginChallengeAsync(DateTimeOffset now, CancellationToken cancellationToken)
    {
        var id = OpaqueToken.Generate();
        var nonce = OpaqueToken.Generate();
        var expiresAt = now.Add(ChallengeLifetime);
        await store.CreateLoginChallengeAsync(id.Hash, nonce.Hash, now, expiresAt, cancellationToken);
        return new GoogleChallenge(id.Reveal(), nonce.Reveal(), expiresAt);
    }

    /// <summary>Crea un desafío de vinculación atado a la cuenta y a la sesión; <c>null</c> si no procede.</summary>
    public async Task<(GoogleLinkChallengeStatus Status, GoogleChallenge? Challenge)> CreateLinkChallengeAsync(
        SessionState session,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var id = OpaqueToken.Generate();
        var nonce = OpaqueToken.Generate();
        var expiresAt = now.Add(ChallengeLifetime);
        var status = await store.CreateLinkChallengeAsync(
            session.SessionId, session.AccountId, id.Hash, nonce.Hash, now, expiresAt, cancellationToken);
        return status == GoogleLinkChallengeStatus.Created
            ? (status, new GoogleChallenge(id.Reveal(), nonce.Reveal(), expiresAt))
            : (status, null);
    }

    /// <summary>Inicio de sesión con Google. <c>null</c> ante cualquier rechazo (respuesta genérica).</summary>
    public async Task<AuthenticatedSession?> LoginAsync(
        string? challengeId,
        string? idToken,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var challengeHash = OpaqueToken.TryHash(challengeId);
        if (challengeHash is null || string.IsNullOrWhiteSpace(idToken))
        {
            return null;
        }

        var claims = await validator.ValidateAsync(idToken, cancellationToken);
        var nonceHash = claims is { EmailVerified: true } ? OpaqueToken.TryHash(claims.Nonce) : null;
        if (claims is null || nonceHash is null)
        {
            return null;
        }

        var refresh = OpaqueToken.Generate();
        var expiresAt = now.Add(options.SessionLifetime);
        var state = await store.LoginAsync(
            challengeHash, nonceHash, claims.Subject, refresh.Hash, now, expiresAt, cancellationToken);
        return state is null
            ? null
            : await authentication.CompleteSessionAsync(state, refresh.Reveal(), expiresAt, cancellationToken);
    }

    /// <summary>Vincula Google a la cuenta de la sesión, previa reautenticación con su contraseña actual.</summary>
    public async Task<GoogleLinkOutcome> LinkAsync(
        SessionState session,
        string? challengeId,
        string? idToken,
        string? password,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var summary = await accounts.FindSummaryByIdAsync(session.AccountId, cancellationToken);
        var credential = summary is null ? null : await accounts.FindByEmailAsync(summary.Email, cancellationToken);
        if (summary is null || credential is null || credential.Id != session.AccountId)
        {
            return GoogleLinkOutcome.SessionNotValid;
        }

        var passwordText = password is { Length: <= PasswordPolicy.MaxLength } ? password : string.Empty;
        if (!await hasher.VerifyAsync(credential.PasswordHash, passwordText, cancellationToken))
        {
            return GoogleLinkOutcome.InvalidPassword;
        }

        var challengeHash = OpaqueToken.TryHash(challengeId);
        if (challengeHash is null || string.IsNullOrWhiteSpace(idToken))
        {
            return GoogleLinkOutcome.InvalidGoogleToken;
        }

        var claims = await validator.ValidateAsync(idToken, cancellationToken);
        var nonceHash = claims is { EmailVerified: true } ? OpaqueToken.TryHash(claims.Nonce) : null;
        if (claims is null || nonceHash is null)
        {
            return GoogleLinkOutcome.InvalidGoogleToken;
        }

        if (claims.Email != credential.Email)
        {
            return GoogleLinkOutcome.EmailMismatch;
        }

        var status = await store.LinkAsync(
            challengeHash, nonceHash, session.SessionId, session.AccountId, credential.CredentialVersion,
            claims.Subject, claims.Email.Value, now, cancellationToken);
        return status switch
        {
            GoogleLinkStatus.Linked => GoogleLinkOutcome.Linked,
            GoogleLinkStatus.ChallengeInvalid => GoogleLinkOutcome.InvalidGoogleToken,
            GoogleLinkStatus.EmailMismatch => GoogleLinkOutcome.EmailMismatch,
            GoogleLinkStatus.Conflict => GoogleLinkOutcome.Conflict,
            _ => GoogleLinkOutcome.SessionNotValid,
        };
    }
}
