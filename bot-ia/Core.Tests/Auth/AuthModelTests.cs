using System.Text.Json;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Core.Tests.Auth;

public class AuthModelTests
{
    private static readonly Guid Id = Guid.Parse("00000000-0000-4000-a000-0000000000a1");
    private static readonly DateTimeOffset T0 = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    // ---------- EmailAddress ----------

    [Theory]
    [InlineData("Ana@Example.COM", "ana@example.com")]
    [InlineData("  ana.perez+pilot@sub.example.com ", "ana.perez+pilot@sub.example.com")]
    public void Parse_ValidEmail_NormalizesCase(string input, string expected) =>
        Assert.Equal(expected, EmailAddress.Parse(input).Value);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("sin-arroba")]
    [InlineData("a@b")]
    [InlineData("a b@example.com")]
    [InlineData("a@@example.com")]
    [InlineData("ñandú@example.com")]
    [InlineData("a@exámple.com")]
    [InlineData("a@example..com")]
    public void Parse_InvalidEmail_Throws(string? input) =>
        Assert.Throws<AuthValidationException>(() => EmailAddress.Parse(input));

    [Fact]
    public void Parse_TooLongEmail_Throws() =>
        Assert.Throws<AuthValidationException>(() => EmailAddress.Parse(new string('a', 250) + "@x.com"));

    [Fact]
    public void Equality_DifferentCaseSameEmail_IsEqual() =>
        Assert.Equal(EmailAddress.Parse("A@X.com"), EmailAddress.Parse("a@x.COM"));

    // ---------- PasswordHash ----------

    [Fact]
    public void PasswordHash_ToStringAndSerialization_NeverExposeTheValue()
    {
        var hash = PasswordHash.FromOpaque("$argon2id$v=19$secreto");

        Assert.DoesNotContain("argon2", hash.ToString());
        Assert.Throws<NotSupportedException>(() => JsonSerializer.Serialize(hash));
        Assert.Equal("$argon2id$v=19$secreto", hash.Reveal());
    }

    [Fact]
    public void AuthAccount_ToStringAndSerialization_NeverExposeTheCredential()
    {
        var account = AuthAccount.Create(
            Id, EmailAddress.Parse("a@x.com"), PasswordHash.FromOpaque("valor-secreto-opaco"), T0, AccountStatus.Active);

        Assert.DoesNotContain("valor-secreto-opaco", account.ToString());
        Assert.DoesNotContain("valor-secreto-opaco", JsonSerializer.Serialize(account));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("con espacio")]
    public void PasswordHash_InvalidValue_Throws(string? value) =>
        Assert.Throws<AuthValidationException>(() => PasswordHash.FromOpaque(value));

    [Fact]
    public void PasswordHash_TooLong_Throws() =>
        Assert.Throws<AuthValidationException>(() => PasswordHash.FromOpaque(new string('x', PasswordHash.MaxLength + 1)));

    // ---------- AuthAccount ----------

    [Fact]
    public void AuthAccount_Create_ExposesVerificationAndStatus()
    {
        var account = AuthAccount.Create(Id, EmailAddress.Parse("a@x.com"), null, null, AccountStatus.Disabled);

        Assert.False(account.IsEmailVerified);
        Assert.False(account.IsActive);
    }

    [Fact]
    public void AuthAccount_EmptyId_Throws() =>
        Assert.Throws<AuthValidationException>(() =>
            AuthAccount.Create(Guid.Empty, EmailAddress.Parse("a@x.com"), null, null, AccountStatus.Active));

    [Fact]
    public void AuthAccount_UnknownStatus_Throws() =>
        Assert.Throws<AuthValidationException>(() =>
            AuthAccount.Create(Id, EmailAddress.Parse("a@x.com"), null, null, (AccountStatus)99));

    // ---------- Roles ----------

    [Theory]
    [InlineData("owner", MembershipRole.Owner)]
    [InlineData("admin", MembershipRole.Admin)]
    [InlineData("user", MembershipRole.User)]
    public void Roles_RoundTripStorage(string stored, MembershipRole role)
    {
        Assert.Equal(role, MembershipRoles.FromStorage(stored));
        Assert.Equal(stored, MembershipRoles.ToStorage(role));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Owner")]
    [InlineData("superadmin")]
    public void Roles_UnknownStoredValue_Throws(string stored) =>
        Assert.Throws<AuthValidationException>(() => MembershipRoles.FromStorage(stored));

    [Fact]
    public void Roles_OnlyOwnerConfiguresBots()
    {
        Assert.True(MembershipRoles.CanConfigureBots(MembershipRole.Owner));
        Assert.False(MembershipRoles.CanConfigureBots(MembershipRole.Admin));
        Assert.False(MembershipRoles.CanConfigureBots(MembershipRole.User));
    }

    // ---------- TenantMembership ----------

    [Fact]
    public void TenantMembership_InvalidValues_Throw()
    {
        Assert.Throws<AuthValidationException>(() =>
            TenantMembership.Create(Guid.Empty, Id, "Negocio", true, MembershipRole.User, true));
        Assert.Throws<AuthValidationException>(() =>
            TenantMembership.Create(Id, Guid.Empty, "Negocio", true, MembershipRole.User, true));
        Assert.Throws<AuthValidationException>(() =>
            TenantMembership.Create(Id, Id, " ", true, MembershipRole.User, true));
    }

    // ---------- MembershipAuthorization ----------

    private static MembershipAuthorization State(
        AccountStatus account = AccountStatus.Active,
        bool verified = true,
        bool tenantActive = true,
        bool membershipActive = true) =>
        MembershipAuthorization.Create(Id, Id, Id, MembershipRole.Owner, account, verified, tenantActive, membershipActive);

    [Fact]
    public void Decision_AllConditionsMet_IsAllowed()
    {
        Assert.Equal(AuthorizationDecision.Allowed, State().Decision);
        Assert.True(State().IsAllowed);
    }

    [Fact]
    public void Decision_FailsClosedWithFixedPrecedence()
    {
        Assert.Equal(AuthorizationDecision.AccountDisabled, State(account: AccountStatus.Disabled, verified: false).Decision);
        Assert.Equal(AuthorizationDecision.EmailNotVerified, State(verified: false, tenantActive: false).Decision);
        Assert.Equal(AuthorizationDecision.TenantSuspended, State(tenantActive: false, membershipActive: false).Decision);
        Assert.Equal(AuthorizationDecision.MembershipInactive, State(membershipActive: false).Decision);
    }

    [Fact]
    public void Evaluate_MissingState_DeniesWithNoMembership() =>
        Assert.Equal(AuthorizationDecision.NoMembership, MembershipAuthorization.Evaluate(null));

    [Fact]
    public void MembershipAuthorization_EmptyIds_Throw() =>
        Assert.Throws<AuthValidationException>(() => MembershipAuthorization.Create(
            Guid.Empty, Id, Id, MembershipRole.User, AccountStatus.Active, true, true, true));

    // ---------- BusinessProvisioningRequest ----------

    private static BusinessProvisioningRequest Request(
        string slug = "panaderia-sol",
        ProvisionedSubscriptionStatus status = ProvisionedSubscriptionStatus.Active,
        DateTimeOffset? trialEndsAt = null,
        DateTimeOffset? periodEnd = null,
        Guid? plan = null,
        string name = "Panadería Sol") =>
        BusinessProvisioningRequest.Create(
            EmailAddress.Parse("dueno@example.com"),
            PasswordHash.FromOpaque("hash-opaco"),
            T0,
            "  Ana Pérez ",
            " +593999999999 ",
            "EC",
            name,
            slug,
            plan ?? Id,
            status,
            trialEndsAt,
            T0,
            periodEnd ?? T0.AddDays(30));

    [Fact]
    public void Provisioning_ValidRequest_TrimsText()
    {
        var request = Request();

        Assert.Equal("Ana Pérez", request.FullName);
        Assert.Equal("+593999999999", request.Phone);
        Assert.DoesNotContain("hash-opaco", request.ToString());
        Assert.DoesNotContain("hash-opaco", JsonSerializer.Serialize(request));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Con Mayusculas")]
    [InlineData("-inicio")]
    [InlineData("fin-")]
    [InlineData("dos--guiones")]
    [InlineData("con_guion_bajo")]
    public void Provisioning_InvalidSlug_Throws(string slug) =>
        Assert.Throws<AuthValidationException>(() => Request(slug: slug));

    [Fact]
    public void Provisioning_InvalidSettings_Throw()
    {
        Assert.Throws<AuthValidationException>(() => Request(plan: Guid.Empty));
        Assert.Throws<AuthValidationException>(() => Request(periodEnd: T0));
        Assert.Throws<AuthValidationException>(() => Request(name: "  "));
        Assert.Throws<AuthValidationException>(() => Request(status: ProvisionedSubscriptionStatus.Trialing));
        Assert.Throws<AuthValidationException>(() => Request(status: (ProvisionedSubscriptionStatus)9));
    }

    [Fact]
    public void Provisioning_TrialWithEnd_IsValid() =>
        Assert.Equal(
            T0.AddDays(7),
            Request(status: ProvisionedSubscriptionStatus.Trialing, trialEndsAt: T0.AddDays(7)).TrialEndsAt);
}
