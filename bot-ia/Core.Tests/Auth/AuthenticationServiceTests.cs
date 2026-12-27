using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Tests.Auth;

/// <summary>Casos de uso de autenticación con dobles en memoria (sin red ni PostgreSQL).</summary>
public class AuthenticationServiceTests
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class Fakes
    {
        public AuthAccount? Account { get; set; }
        public List<TenantMembership> Memberships { get; } = [];
        public List<(string Hash, Guid? Tenant)> Created { get; } = [];
        public RefreshRotation Rotation { get; set; } = new(RefreshStatus.Invalid, null, null);
        public bool IssueResult { get; set; } = true;
        public bool ResetResult { get; set; } = true;
        public List<AuthEmailMessage> Emails { get; } = [];
        public bool EmailConfigured { get; set; } = true;
        public Exception? EmailFailure { get; set; }
        public Exception? LookupFailure { get; set; }
        public List<PasswordHash?> VerifiedAgainst { get; } = [];
        public bool PasswordMatches { get; set; } = true;
        public long CurrentCredentialVersion { get; set; } = 1;
        public Exception? ProvisionFailure { get; set; }
        public int Provisioned { get; set; }
    }

    private sealed class Stub(Fakes f) : IAuthAccountRepository, IBusinessProvisioner, IAuthSessionStore, IAccountTokenStore,
        IAccountPasswordHasher, IAuthEmailSender
    {
        public bool IsConfigured => f.EmailConfigured;

        public Task<AuthAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken) =>
            f.LookupFailure is { } failure ? throw failure
                : Task.FromResult(f.Account is not null && f.Account.Email == email ? f.Account : null);

        public Task<AuthAccount?> FindSummaryByIdAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult(f.Account is { } a && a.Id == accountId ? a with { PasswordHash = null } : null);

        public Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(Guid accountId, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<TenantMembership>>(f.Memberships);

        public Task<MembershipAuthorization?> ResolveMembershipAsync(Guid accountId, Guid tenantId, CancellationToken cancellationToken) =>
            Task.FromResult<MembershipAuthorization?>(null);

        public Task<ProvisionedBusiness> ProvisionAsync(BusinessProvisioningRequest request, CancellationToken cancellationToken)
        {
            f.Provisioned++;
            return f.ProvisionFailure is null
                ? Task.FromResult(new ProvisionedBusiness(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid()))
                : throw f.ProvisionFailure;
        }

        public Task<SessionState?> CreateAsync(Guid accountId, long credentialVersion, string refreshTokenHash, DateTimeOffset now, DateTimeOffset expiresAt, Guid? tenantId, CancellationToken cancellationToken)
        {
            if (credentialVersion != f.CurrentCredentialVersion)
            {
                return Task.FromResult<SessionState?>(null);
            }

            f.Created.Add((refreshTokenHash, tenantId));
            var membership = f.Memberships.FirstOrDefault(m => m.TenantId == tenantId);
            return Task.FromResult<SessionState?>(new SessionState(Guid.NewGuid(), accountId, tenantId, membership?.MembershipId, 0));
        }

        public Task<SessionState?> GetAsync(Guid sessionId, Guid accountId, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult<SessionState?>(null);

        public Task<RefreshRotation> RotateAsync(string currentHash, string newHash, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(f.Rotation);

        public Task<SessionState?> SelectTenantAsync(Guid sessionId, Guid accountId, Guid tenantId, DateTimeOffset now, CancellationToken cancellationToken)
        {
            var membership = f.Memberships.FirstOrDefault(m => m.TenantId == tenantId);
            return Task.FromResult(membership is null ? null : new SessionState(sessionId, accountId, tenantId, membership.MembershipId, 1));
        }

        public Task<bool> RevokeAsync(Guid sessionId, Guid accountId, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(true);

        public Task<bool> IssueAsync(Guid accountId, AccountTokenPurpose purpose, string tokenHash, DateTimeOffset now, DateTimeOffset expiresAt, TimeSpan minimumInterval, CancellationToken cancellationToken) =>
            Task.FromResult(f.IssueResult);

        public Task<bool> VerifyEmailAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(f.IssueResult);

        public Task<bool> ResetPasswordAsync(string tokenHash, PasswordHash newPassword, DateTimeOffset now, CancellationToken cancellationToken) => Task.FromResult(f.ResetResult);

        public Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken) => Task.FromResult(PasswordHash.FromOpaque("hash-opaco"));

        public Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken)
        {
            f.VerifiedAgainst.Add(stored);
            return Task.FromResult(stored is not null && f.PasswordMatches);
        }

        public Task SendAsync(AuthEmailMessage message, CancellationToken cancellationToken)
        {
            f.Emails.Add(message);
            return f.EmailFailure is { } failure ? Task.FromException(failure) : Task.CompletedTask;
        }
    }

    private static (AuthenticationService Service, Fakes Fakes) Build()
    {
        var fakes = new Fakes();
        var stub = new Stub(fakes);
        return (new AuthenticationService(stub, stub, stub, stub, stub, stub, new AuthenticationOptions()), fakes);
    }

    private static AuthAccount Account(bool verified = true, AccountStatus status = AccountStatus.Active) =>
        AuthAccount.Create(Guid.NewGuid(), EmailAddress.Parse("ana@example.com"), PasswordHash.FromOpaque("hash"), verified ? Now : null, status)
            with { CredentialVersion = 1 };

    [Fact]
    public async Task ForgotPassword_DeliveryUnavailable_CompletesWithGenericOutcome()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        fakes.EmailFailure = new AuthEmailUnavailableException("Proveedor no disponible.");
        await service.ForgotPasswordAsync(fakes.Account.Email, Now, CancellationToken.None);
        Assert.Single(fakes.Emails);
    }

    [Fact]
    public async Task ForgotPassword_Unconfigured_StopsBeforeAccountLookup()
    {
        var (service, fakes) = Build();
        fakes.EmailConfigured = false;
        fakes.LookupFailure = new InvalidOperationException();
        await Assert.ThrowsAsync<AuthEmailUnavailableException>(() =>
            service.ForgotPasswordAsync(Account().Email, Now, CancellationToken.None));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ForgotPassword_UnexpectedFailure_Propagates(bool lookup)
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        var failure = new InvalidOperationException();
        if (lookup)
        {
            fakes.LookupFailure = failure;
        }
        else
        {
            fakes.EmailFailure = failure;
        }

        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() =>
            service.ForgotPasswordAsync(fakes.Account.Email, Now, CancellationToken.None)));
    }

    [Fact]
    public async Task ForgotPassword_CanceledDelivery_Propagates()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        fakes.EmailFailure = new OperationCanceledException();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            service.ForgotPasswordAsync(fakes.Account.Email, Now, CancellationToken.None));
    }

    [Fact]
    public async Task LoginAsync_CredentialVersionChanged_ReturnsInvalidCredentials()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        fakes.CurrentCredentialVersion = 2;

        var result = await service.LoginAsync("ana@example.com", "x", Now, default);

        Assert.Equal(LoginOutcome.InvalidCredentials, result.Outcome);
        Assert.Null(result.Session);
        Assert.Empty(fakes.Created);
    }

    private static TenantMembership Membership(bool active = true, bool tenantActive = true, MembershipRole role = MembershipRole.Owner) =>
        TenantMembership.Create(Guid.NewGuid(), Guid.NewGuid(), "Negocio", tenantActive, role, active);

    private static RegistrationPlan Plan => new(Guid.NewGuid(), ProvisionedSubscriptionStatus.Active, null, 30);

    [Fact]
    public async Task Login_SingleEligibleMembership_AutoSelectsIt()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        var membership = Membership();
        fakes.Memberships.AddRange([membership, Membership(active: false), Membership(tenantActive: false)]);

        var result = await service.LoginAsync("ANA@example.com", "x", Now, default);

        Assert.Equal(LoginOutcome.Success, result.Outcome);
        Assert.Equal(membership.TenantId, result.Session!.State.TenantId);
        Assert.Single(result.Session.EligibleMemberships);
        Assert.Null(result.Session.Account.PasswordHash);
        Assert.Equal(Now.AddDays(7), result.Session.RefreshExpiresAt);
        // Solo se persiste el hash del refresh token, nunca su valor.
        Assert.NotEqual(result.Session.RefreshToken, fakes.Created.Single().Hash);
        Assert.Equal(OpaqueToken.TryHash(result.Session.RefreshToken), fakes.Created.Single().Hash);
    }

    [Fact]
    public async Task Login_MultipleOrZeroEligibleMemberships_DoesNotAutoSelect()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();

        var none = await service.LoginAsync("ana@example.com", "x", Now, default);
        fakes.Memberships.AddRange([Membership(), Membership()]);
        var many = await service.LoginAsync("ana@example.com", "x", Now, default);

        Assert.Null(none.Session!.State.TenantId);
        Assert.Empty(none.Session.EligibleMemberships);
        Assert.Null(many.Session!.State.TenantId);
        Assert.Equal(2, many.Session.EligibleMemberships.Count);
    }

    [Fact]
    public async Task Login_UnknownMalformedOrWrongPassword_VerifiesAnyway_AndReturnsTheSameOutcome()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();

        var unknown = await service.LoginAsync("otro@example.com", "x", Now, default);
        var phone = await service.LoginAsync("+593999111222", "x", Now, default);
        fakes.PasswordMatches = false;
        var wrong = await service.LoginAsync("ana@example.com", "x", Now, default);

        Assert.All([unknown, phone, wrong], result =>
        {
            Assert.Equal(LoginOutcome.InvalidCredentials, result.Outcome);
            Assert.Null(result.Session);
        });
        // Siempre hubo una verificación; sin cuenta se hizo contra el señuelo (null).
        Assert.Equal(3, fakes.VerifiedAgainst.Count);
        Assert.Null(fakes.VerifiedAgainst[0]);
        Assert.Null(fakes.VerifiedAgainst[1]);
        Assert.Empty(fakes.Created);
    }

    [Fact]
    public async Task Login_UnverifiedOrDisabledAccount_NeverCreatesASession()
    {
        var (service, fakes) = Build();
        fakes.Account = Account(verified: false);
        var unverified = await service.LoginAsync("ana@example.com", "x", Now, default);
        fakes.Account = Account(status: AccountStatus.Disabled);
        var disabled = await service.LoginAsync("ana@example.com", "x", Now, default);

        Assert.Equal(LoginOutcome.EmailNotVerified, unverified.Outcome);
        Assert.Equal(LoginOutcome.InvalidCredentials, disabled.Outcome);
        Assert.Empty(fakes.Created);
    }

    [Fact]
    public async Task Login_PasswordLongerThanTheMaximum_IsNeverTruncatedIntoAMatch()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        var seen = new List<string>();
        var stub = new Stub(fakes);
        var service2 = new AuthenticationService(stub, stub, stub, stub, new RecordingHasher(seen), stub, new AuthenticationOptions());

        await service2.LoginAsync("ana@example.com", new string('a', PasswordPolicy.MaxLength + 1), Now, default);

        Assert.Equal(string.Empty, Assert.Single(seen));
    }

    private sealed class RecordingHasher(List<string> seen) : IAccountPasswordHasher
    {
        public Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken) => Task.FromResult(PasswordHash.FromOpaque("h"));

        public Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken)
        {
            seen.Add(password);
            return Task.FromResult(true);
        }
    }

    [Fact]
    public async Task Refresh_RejectedRotations_ReturnNull_AndNoReplacementTokenLeaks()
    {
        var (service, fakes) = Build();
        var valid = OpaqueToken.Generate().Reveal();

        foreach (var status in new[] { RefreshStatus.Invalid, RefreshStatus.Replayed, RefreshStatus.Expired, RefreshStatus.Denied })
        {
            fakes.Rotation = new RefreshRotation(status, null, null);
            Assert.Null(await service.RefreshAsync(valid, Now, default));
        }

        Assert.Null(await service.RefreshAsync("no-es-un-token", Now, default));
        Assert.Null(await service.RefreshAsync(null, Now, default));
    }

    [Fact]
    public async Task Refresh_Rotated_ReturnsNewTokenWithEligibleMembershipsOnly()
    {
        var (service, fakes) = Build();
        fakes.Account = Account();
        fakes.Memberships.AddRange([Membership(), Membership(active: false)]);
        fakes.Rotation = new RefreshRotation(RefreshStatus.Rotated, new SessionState(Guid.NewGuid(), fakes.Account.Id, null, null, 0), Now.AddDays(3));
        var presented = OpaqueToken.Generate().Reveal();

        var session = await service.RefreshAsync(presented, Now, default);

        Assert.NotNull(session);
        Assert.NotEqual(presented, session.RefreshToken);
        Assert.Single(session.EligibleMemberships);
        Assert.Equal(Now.AddDays(3), session.RefreshExpiresAt);
    }

    [Fact]
    public async Task Register_WithoutEmailProvider_FailsClosedBeforeTouchingAnything()
    {
        var (service, fakes) = Build();
        fakes.EmailConfigured = false;

        await Assert.ThrowsAsync<AuthEmailUnavailableException>(() => service.RegisterAsync(
            new RegistrationRequest("a@example.com", new string('a', 20), "Ana", "Tienda", null, null), Plan, Now, default));

        Assert.Equal(0, fakes.Provisioned);
    }

    [Fact]
    public async Task Register_DuplicateEmail_IsSilentlyIgnoredWithoutSendingMail()
    {
        var (service, fakes) = Build();
        fakes.ProvisionFailure = new AuthConflictException(AuthConflictReason.EmailAlreadyRegistered);

        await service.RegisterAsync(
            new RegistrationRequest("a@example.com", new string('a', 20), "Ana", "Tienda", null, null), Plan, Now, default);

        Assert.Empty(fakes.Emails);
    }

    [Fact]
    public async Task Register_Success_SendsOnlyAVerificationToken_AndNeverCreatesASession()
    {
        var (service, fakes) = Build();

        await service.RegisterAsync(
            new RegistrationRequest("A@Example.com", new string('a', 20), "Ana", "Tienda", null, null), Plan, Now, default);

        var message = Assert.Single(fakes.Emails);
        Assert.Equal(AccountTokenPurpose.VerifyEmail, message.Purpose);
        Assert.Equal("a@example.com", message.To.Value);
        Assert.Equal(Now.AddHours(24), message.ExpiresAt);
        Assert.Empty(fakes.Created);
    }

    [Fact]
    public async Task Register_InvalidInputsAndPlans_AreRejected()
    {
        var (service, _) = Build();

        await Assert.ThrowsAsync<AuthValidationException>(() => service.RegisterAsync(
            new RegistrationRequest("a@example.com", "corta", "Ana", "Tienda", null, null), Plan, Now, default));
        await Assert.ThrowsAsync<AuthValidationException>(() => service.RegisterAsync(
            new RegistrationRequest("no-es-correo", new string('a', 20), "Ana", "Tienda", null, null), Plan, Now, default));
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.RegisterAsync(
            new RegistrationRequest("a@example.com", new string('a', 20), "Ana", "Tienda", null, null),
            new RegistrationPlan(Guid.NewGuid(), ProvisionedSubscriptionStatus.Trialing, null, 30), Now, default));
    }

    [Fact]
    public async Task ForgotPasswordAndResend_NeverMailUnknownDisabledOrAlreadyVerifiedAccounts()
    {
        var (service, fakes) = Build();
        var email = EmailAddress.Parse("ana@example.com");

        await service.ForgotPasswordAsync(email, Now, default);
        await service.ResendVerificationAsync(email, Now, default);
        Assert.Empty(fakes.Emails);

        fakes.Account = Account(status: AccountStatus.Disabled);
        await service.ForgotPasswordAsync(email, Now, default);
        fakes.Account = Account(verified: true);
        await service.ResendVerificationAsync(email, Now, default);
        Assert.Empty(fakes.Emails);

        await service.ForgotPasswordAsync(email, Now, default);
        var message = Assert.Single(fakes.Emails);
        Assert.Equal(AccountTokenPurpose.ResetPassword, message.Purpose);
        Assert.Equal(Now.AddMinutes(30), message.ExpiresAt);

        // Si el almacén no emite (intervalo mínimo), no se envía correo.
        fakes.IssueResult = false;
        await service.ForgotPasswordAsync(email, Now, default);
        Assert.Single(fakes.Emails);
    }

    [Fact]
    public async Task ResetPassword_ValidatesThePolicyBeforeConsumingTheToken()
    {
        var (service, fakes) = Build();
        fakes.ResetResult = true;
        var token = OpaqueToken.Generate().Reveal();

        await Assert.ThrowsAsync<AuthValidationException>(() => service.ResetPasswordAsync(token, "corta", Now, default));
        Assert.True(await service.ResetPasswordAsync(token, new string('a', 15), Now, default));
        Assert.False(await service.ResetPasswordAsync("no-es-token", new string('a', 15), Now, default));
        fakes.ResetResult = false;
        Assert.False(await service.ResetPasswordAsync(token, new string('a', 15), Now, default));
    }

    [Fact]
    public async Task SelectTenant_ReturnsOnlyMembershipsOfTheAccount()
    {
        var (service, fakes) = Build();
        var mine = Membership();
        fakes.Memberships.Add(mine);

        var ok = await service.SelectTenantAsync(Guid.NewGuid(), Guid.NewGuid(), mine.TenantId, Now, default);
        var denied = await service.SelectTenantAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Now, default);

        Assert.Equal(mine.MembershipId, ok!.Value.Membership.MembershipId);
        Assert.Null(denied);
    }
}
