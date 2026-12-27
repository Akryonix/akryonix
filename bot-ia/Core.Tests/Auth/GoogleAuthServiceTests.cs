using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Tests.Auth;

/// <summary>Reglas del inicio de sesión y la vinculación con Google, con dobles en memoria.</summary>
public class GoogleAuthServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly EmailAddress Ana = EmailAddress.Parse("ana@example.com");

    private sealed class State
    {
        public GoogleIdentityClaims? Claims { get; set; }
        public bool PasswordMatches { get; set; } = true;
        public GoogleLinkStatus LinkStatus { get; set; } = GoogleLinkStatus.Linked;
        public SessionState? LoginResult { get; set; }
        public AuthAccount? Account { get; set; }
        public int Validations { get; set; }
        public int LinkCalls { get; set; }
        public int LoginCalls { get; set; }
        public (string Challenge, string Nonce, string Subject, string Email, long Version)? LastCall { get; set; }
        public List<(string ChallengeHash, string NonceHash, DateTimeOffset Expires)> Challenges { get; } = [];
    }

    private sealed class Doubles(State s) : IGoogleIdTokenValidator, IGoogleIdentityStore, IAuthAccountRepository, IAccountPasswordHasher
    {
        public Task<GoogleIdentityClaims?> ValidateAsync(string idToken, CancellationToken cancellationToken)
        {
            s.Validations++;
            return Task.FromResult(s.Claims);
        }

        public Task CreateLoginChallengeAsync(string challengeHash, string nonceHash, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            s.Challenges.Add((challengeHash, nonceHash, expiresAt));
            return Task.CompletedTask;
        }

        public Task<GoogleLinkChallengeStatus> CreateLinkChallengeAsync(Guid sessionId, Guid accountId, string challengeHash, string nonceHash, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            s.Challenges.Add((challengeHash, nonceHash, expiresAt));
            return Task.FromResult(GoogleLinkChallengeStatus.Created);
        }

        public Task<SessionState?> LoginAsync(string challengeHash, string nonceHash, string subject, string refreshTokenHash, DateTimeOffset now, DateTimeOffset expiresAt, CancellationToken cancellationToken)
        {
            s.LoginCalls++;
            s.LastCall = (challengeHash, nonceHash, subject, string.Empty, 0);
            return Task.FromResult(s.LoginResult);
        }

        public Task<GoogleLinkStatus> LinkAsync(string challengeHash, string nonceHash, Guid sessionId, Guid accountId, long credentialVersion, string subject, string googleEmail, DateTimeOffset now, CancellationToken cancellationToken)
        {
            s.LinkCalls++;
            s.LastCall = (challengeHash, nonceHash, subject, googleEmail, credentialVersion);
            return Task.FromResult(s.LinkStatus);
        }

        public Task<AuthAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken) =>
            Task.FromResult(s.Account is not null && s.Account.Email == email ? s.Account : null);

        public Task<AuthAccount?> FindSummaryByIdAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult(s.Account is { } a && a.Id == accountId ? a with { PasswordHash = null } : null);

        public Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TenantMembership>>([]);

        public Task<MembershipAuthorization?> ResolveMembershipAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<MembershipAuthorization?>(null);

        public Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken) => Task.FromResult(PasswordHash.FromOpaque("h"));

        public Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken) =>
            Task.FromResult(stored is not null && s.PasswordMatches);
    }

    private static (GoogleAuthService Service, State State) Build()
    {
        var state = new State
        {
            Account = AuthAccount.Create(Guid.NewGuid(), Ana, PasswordHash.FromOpaque("hash"), Now, AccountStatus.Active) with { CredentialVersion = 7 },
        };
        var d = new Doubles(state);
        var authentication = new AuthenticationService(d, null!, null!, null!, d, null!, new AuthenticationOptions());
        return (new GoogleAuthService(d, d, d, d, authentication, new AuthenticationOptions()), state);
    }

    private static string Nonce() => OpaqueToken.Generate().Reveal();

    private static GoogleIdentityClaims Claims(string? nonce = null, bool verified = true, string email = "ana@example.com") =>
        new("sub-1", EmailAddress.Parse(email), verified, nonce ?? Nonce());

    private static SessionState Session(State s) => new(Guid.NewGuid(), s.Account!.Id, null, null, 0);

    [Fact]
    public async Task CreateLoginChallenge_StoresOnlyHashesAndExpiresInFiveMinutes()
    {
        var (service, state) = Build();

        var challenge = await service.CreateLoginChallengeAsync(Now, default);

        var stored = Assert.Single(state.Challenges);
        Assert.Equal(OpaqueToken.TryHash(challenge.ChallengeId), stored.ChallengeHash);
        Assert.Equal(OpaqueToken.TryHash(challenge.Nonce), stored.NonceHash);
        Assert.NotEqual(challenge.ChallengeId, stored.ChallengeHash);
        Assert.Equal(Now.AddMinutes(5), stored.Expires);
        Assert.NotEqual(challenge.ChallengeId, challenge.Nonce);
    }

    [Fact]
    public async Task Login_ImpossibleChallengeOrEmptyToken_ReturnsNullWithoutValidatingOrTouchingTheStore()
    {
        var (service, state) = Build();

        Assert.Null(await service.LoginAsync("corto", "token", Now, default));
        Assert.Null(await service.LoginAsync(null, "token", Now, default));
        Assert.Null(await service.LoginAsync(Nonce(), " ", Now, default));

        Assert.Equal(0, state.Validations);
        Assert.Equal(0, state.LoginCalls);
    }

    [Fact]
    public async Task Login_InvalidTokenUnverifiedEmailOrBadNonceFormat_NeverReachesTheStore()
    {
        var (service, state) = Build();
        var id = Nonce();

        state.Claims = null;
        Assert.Null(await service.LoginAsync(id, "token", Now, default));
        state.Claims = Claims(verified: false);
        Assert.Null(await service.LoginAsync(id, "token", Now, default));
        state.Claims = Claims(nonce: "x");
        Assert.Null(await service.LoginAsync(id, "token", Now, default));

        Assert.Equal(0, state.LoginCalls);
    }

    [Fact]
    public async Task Login_UnlinkedOrDeniedByStore_ReturnsNull()
    {
        var (service, state) = Build();
        state.Claims = Claims();
        state.LoginResult = null;

        Assert.Null(await service.LoginAsync(Nonce(), "token", Now, default));
        Assert.Equal(1, state.LoginCalls);
    }

    [Fact]
    public async Task Login_ValidLinkedIdentity_PassesTheHashedNonceAndSubjectAndReturnsTheSession()
    {
        var (service, state) = Build();
        var claims = Claims();
        state.Claims = claims;
        var id = Nonce();
        state.LoginResult = new SessionState(Guid.NewGuid(), state.Account!.Id, null, null, 0);

        var result = await service.LoginAsync(id, "token", Now, default);

        Assert.NotNull(result);
        Assert.Equal(OpaqueToken.TryHash(id), state.LastCall!.Value.Challenge);
        Assert.Equal(OpaqueToken.TryHash(claims.Nonce), state.LastCall.Value.Nonce);
        Assert.Equal("sub-1", state.LastCall.Value.Subject);
        Assert.Equal(Now.AddDays(7), result.RefreshExpiresAt);
        Assert.Null(result.Account.PasswordHash);
    }

    [Fact]
    public async Task Link_WrongPassword_FailsBeforeValidatingGoogleOrTouchingTheStore()
    {
        var (service, state) = Build();
        state.PasswordMatches = false;
        state.Claims = Claims();

        var outcome = await service.LinkAsync(Session(state), Nonce(), "token", "mala", Now, default);

        Assert.Equal(GoogleLinkOutcome.InvalidPassword, outcome);
        Assert.Equal(0, state.Validations);
        Assert.Equal(0, state.LinkCalls);
    }

    [Fact]
    public async Task Link_PasswordLongerThanTheMaximum_IsNotTruncatedIntoAMatch()
    {
        var (service, state) = Build();
        state.PasswordMatches = false;

        var outcome = await service.LinkAsync(Session(state), Nonce(), "token", new string('a', PasswordPolicy.MaxLength + 1), Now, default);

        Assert.Equal(GoogleLinkOutcome.InvalidPassword, outcome);
    }

    [Fact]
    public async Task Link_UnknownAccountInSession_ReturnsSessionNotValid()
    {
        var (service, state) = Build();

        var outcome = await service.LinkAsync(new SessionState(Guid.NewGuid(), Guid.NewGuid(), null, null, 0), Nonce(), "token", "x", Now, default);

        Assert.Equal(GoogleLinkOutcome.SessionNotValid, outcome);
        Assert.Equal(0, state.LinkCalls);
    }

    [Fact]
    public async Task Link_InvalidTokenUnverifiedEmailOrMissingChallenge_IsRejected()
    {
        var (service, state) = Build();
        var session = Session(state);

        state.Claims = null;
        Assert.Equal(GoogleLinkOutcome.InvalidGoogleToken, await service.LinkAsync(session, Nonce(), "token", "ok", Now, default));
        state.Claims = Claims(verified: false);
        Assert.Equal(GoogleLinkOutcome.InvalidGoogleToken, await service.LinkAsync(session, Nonce(), "token", "ok", Now, default));
        state.Claims = Claims();
        Assert.Equal(GoogleLinkOutcome.InvalidGoogleToken, await service.LinkAsync(session, "corto", "token", "ok", Now, default));

        Assert.Equal(0, state.LinkCalls);
    }

    [Fact]
    public async Task Link_GoogleEmailDifferentFromLocalEmail_IsRejectedWithoutTouchingTheStore()
    {
        var (service, state) = Build();
        state.Claims = Claims(email: "otra@example.com");

        var outcome = await service.LinkAsync(Session(state), Nonce(), "token", "ok", Now, default);

        Assert.Equal(GoogleLinkOutcome.EmailMismatch, outcome);
        Assert.Equal(0, state.LinkCalls);
    }

    [Fact]
    public async Task Link_Valid_SendsTheCredentialVersionReadWithThePasswordAndReturnsLinked()
    {
        var (service, state) = Build();
        state.Claims = Claims(email: "ANA@example.com");

        var outcome = await service.LinkAsync(Session(state), Nonce(), "token", "ok", Now, default);

        Assert.Equal(GoogleLinkOutcome.Linked, outcome);
        Assert.Equal(7, state.LastCall!.Value.Version);
        Assert.Equal("ana@example.com", state.LastCall.Value.Email);
    }

    [Theory]
    [InlineData(GoogleLinkStatus.Conflict, GoogleLinkOutcome.Conflict)]
    [InlineData(GoogleLinkStatus.ChallengeInvalid, GoogleLinkOutcome.InvalidGoogleToken)]
    [InlineData(GoogleLinkStatus.EmailMismatch, GoogleLinkOutcome.EmailMismatch)]
    [InlineData(GoogleLinkStatus.CredentialChanged, GoogleLinkOutcome.SessionNotValid)]
    [InlineData(GoogleLinkStatus.SessionNotValid, GoogleLinkOutcome.SessionNotValid)]
    [InlineData(GoogleLinkStatus.AccountNotEligible, GoogleLinkOutcome.SessionNotValid)]
    public async Task Link_StoreStatuses_MapToOutcomes(GoogleLinkStatus status, GoogleLinkOutcome expected)
    {
        var (service, state) = Build();
        state.Claims = Claims();
        state.LinkStatus = status;

        Assert.Equal(expected, await service.LinkAsync(Session(state), Nonce(), "token", "ok", Now, default));
    }

    [Fact]
    public void RedactedToStrings_DoNotLeakNonceSubjectOrEmail()
    {
        var claims = Claims();
        var challenge = new GoogleChallenge("id-secreto", "nonce-secreto", Now);

        Assert.DoesNotContain(claims.Nonce, claims.ToString());
        Assert.DoesNotContain("ana@example.com", claims.ToString());
        Assert.DoesNotContain("sub-1", claims.ToString());
        Assert.DoesNotContain("id-secreto", challenge.ToString());
        Assert.DoesNotContain("nonce-secreto", challenge.ToString());
    }
}
