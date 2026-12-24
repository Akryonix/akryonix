using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Akryonix.BotIa.Infrastructure.Persistence;
using Akryonix.BotIa.Infrastructure.Tests.Database;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Pruebas de integración de identidad global, membresías y aprovisionamiento contra la base local con el rol de
/// aplicación. Cada prueba usa correos y negocios propios y los elimina (tenants primero, luego cuentas) con el
/// ejecutor administrativo, único con acceso a la tabla de credenciales.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class AuthFoundationTests(DatabaseFixture database) : IAsyncLifetime
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);

    private readonly List<Guid> tenants = [];
    private readonly List<Guid> accountIds = [];
    private Guid planId;

    private PostgresAuthAccountRepository Accounts => new(database.DataSource);

    private PostgresBusinessProvisioner Provisioner => new(database.DataSource);

    public async Task InitializeAsync()
    {
        _ = AdminDatabase.ApplicationConnectionString();
        AdminDatabase.ValidateSameTarget(AdminDatabase.ConnectionString(), database.DataSource.ConnectionString);
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("SELECT id FROM saas_plans WHERE code = 'starter'", connection);
        planId = (Guid)(await command.ExecuteScalarAsync())!;
    }

    public async Task DisposeAsync()
    {
        await AdminDatabase.ExecuteAsync(null, "DELETE FROM tenants WHERE id = ANY(@ids)", ("ids", tenants.ToArray()));
        await AdminDatabase.ExecuteAsync(
            null, "DELETE FROM auth_accounts WHERE id = ANY(@ids)", ("ids", accountIds.ToArray()));
    }

    private static string Unique() => Guid.NewGuid().ToString("N")[..12];

    private BusinessProvisioningRequest NewRequest(
        string? email = null,
        string? slug = null,
        Guid? plan = null,
        DateTimeOffset? verifiedAt = null,
        PasswordHash? hash = null)
    {
        email ??= $"owner-{Unique()}@example.com";
        return BusinessProvisioningRequest.Create(
            EmailAddress.Parse(email),
            hash ?? PasswordHash.FromOpaque("hash-opaco-de-prueba"),
            verifiedAt ?? Start,
            "Dueño de Prueba",
            "+593999999999",
            "EC",
            "Negocio de prueba",
            slug ?? $"neg-{Unique()}",
            plan ?? planId,
            ProvisionedSubscriptionStatus.Active,
            null,
            Start,
            Start.AddDays(30));
    }

    private async Task<ProvisionedBusiness> ProvisionAsync(BusinessProvisioningRequest request)
    {
        var result = await Provisioner.ProvisionAsync(request, CancellationToken.None);
        tenants.Add(result.TenantId);
        accountIds.Add(result.AccountId);
        return result;
    }

    /// <summary>Crea otro negocio y vincula la cuenta como membresía propia (rol y estado independientes).</summary>
    private async Task<Guid> AddMembershipAsync(
        Guid accountId,
        string email,
        string role,
        bool isActive = true,
        Guid? tenantId = null)
    {
        var tenant = tenantId ?? (await IsolatedTenantAsync());
        var membershipId = Guid.NewGuid();
        await using var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None);
        await using var command = scope.CreateCommand("""
            INSERT INTO users (id, tenant_id, account_id, email, full_name, role, is_active)
            VALUES (@id, @t, @account, @email, 'Persona', @role, @active)
            """);
        command.Parameters.AddWithValue("id", membershipId);
        command.Parameters.AddWithValue("t", tenant);
        command.Parameters.AddWithValue("account", accountId);
        command.Parameters.AddWithValue("email", email);
        command.Parameters.AddWithValue("role", role);
        command.Parameters.AddWithValue("active", isActive);
        await command.ExecuteNonQueryAsync();
        await scope.CommitAsync(CancellationToken.None);
        return membershipId;
    }

    private async Task<Guid> IsolatedTenantAsync()
    {
        var id = Guid.NewGuid();
        await using var connection = await database.DataSource.OpenConnectionAsync();
        await using var command = new NpgsqlCommand("INSERT INTO tenants (id, name, slug) VALUES (@id, 'Negocio extra', @slug)", connection);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("slug", $"extra-{Unique()}");
        await command.ExecuteNonQueryAsync();
        tenants.Add(id);
        return id;
    }

    // ---------- Aprovisionamiento ----------

    [Fact]
    public async Task ProvisionAsync_ValidRequest_CreatesAccountBusinessOwnerAndSubscriptionAtomically()
    {
        var request = NewRequest();

        var result = await ProvisionAsync(request);

        var account = await Accounts.FindByEmailAsync(request.Email, CancellationToken.None);
        Assert.NotNull(account);
        Assert.Equal(result.AccountId, account.Id);
        Assert.Equal("hash-opaco-de-prueba", account.PasswordHash!.Reveal());
        Assert.True(account.IsEmailVerified);
        var membership = Assert.Single(await Accounts.ListMembershipsAsync(account.Id, CancellationToken.None));
        Assert.Equal((result.MembershipId, result.TenantId, MembershipRole.Owner, true), (membership.MembershipId, membership.TenantId, membership.Role, membership.IsActive));
        Assert.Equal(AuthorizationDecision.Allowed,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(account.Id, result.TenantId, CancellationToken.None)));

        // La suscripción existe y la membresía no guarda copia de la contraseña.
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM subscriptions WHERE tenant_id = @t AND plan_id = @p", ("t", result.TenantId), ("p", planId)));
        Assert.True(await AdminDatabase.ScalarAsync<bool>(null, "SELECT password_hash IS NULL FROM users WHERE id = @id", ("id", result.MembershipId)));
        Assert.Equal("+593999999999", await AdminDatabase.ScalarAsync<string>(null, "SELECT phone FROM users WHERE id = @id", ("id", result.MembershipId)));
    }

    [Fact]
    public async Task ProvisionAsync_ExistingEmailInAnyCase_IsRejectedWithoutAttachingOrCreatingBusinesses()
    {
        var first = NewRequest(email: $"Dueno-{Unique()}@Example.com");
        await ProvisionAsync(first);
        var secondSlug = $"neg-{Unique()}";

        var exception = await Assert.ThrowsAsync<AuthConflictException>(() => Provisioner.ProvisionAsync(
            NewRequest(email: first.Email.Value.ToUpperInvariant(), slug: secondSlug), CancellationToken.None));

        Assert.Equal(AuthConflictReason.EmailAlreadyRegistered, exception.Reason);
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM tenants WHERE slug = @s", ("s", secondSlug)));
        var account = await Accounts.FindByEmailAsync(first.Email, CancellationToken.None);
        Assert.Single(await Accounts.ListMembershipsAsync(account!.Id, CancellationToken.None));
    }

    [Fact]
    public async Task DisposeAsync_FailedRegistrationWithExistingEmail_PreservesPreexistingAccount()
    {
        var existingAccountId = Guid.NewGuid();
        var email = $"existente-{Unique()}@example.com";
        await AdminDatabase.ExecuteAsync(
            null,
            "INSERT INTO auth_accounts (id, email, password_hash) VALUES (@id, @email, 'hash-existente')",
            ("id", existingAccountId),
            ("email", email));

        try
        {
            var exception = await Assert.ThrowsAsync<AuthConflictException>(() =>
                Provisioner.ProvisionAsync(NewRequest(email: email), CancellationToken.None));
            Assert.Equal(AuthConflictReason.EmailAlreadyRegistered, exception.Reason);

            await DisposeAsync();

            Assert.Equal(
                1,
                await AdminDatabase.ScalarAsync<long>(
                    null,
                    "SELECT count(*) FROM auth_accounts WHERE id = @id",
                    ("id", existingAccountId)));
        }
        finally
        {
            await AdminDatabase.ExecuteAsync(
                null,
                "DELETE FROM auth_accounts WHERE id = @id",
                ("id", existingAccountId));
        }
    }

    [Fact]
    public async Task ProvisionAsync_SlugConflict_RollsBackTheNewAccount()
    {
        var first = NewRequest();
        await ProvisionAsync(first);
        var other = NewRequest(slug: first.BusinessSlug);

        var exception = await Assert.ThrowsAsync<AuthConflictException>(() => Provisioner.ProvisionAsync(other, CancellationToken.None));

        Assert.Equal(AuthConflictReason.BusinessSlugAlreadyExists, exception.Reason);
        Assert.Null(await Accounts.FindByEmailAsync(other.Email, CancellationToken.None));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM tenants WHERE slug = @s", ("s", first.BusinessSlug)));
    }

    [Fact]
    public async Task ProvisionAsync_UnknownPlan_RollsBackEverything()
    {
        var request = NewRequest(plan: Guid.NewGuid());

        var exception = await Assert.ThrowsAsync<AuthConflictException>(() => Provisioner.ProvisionAsync(request, CancellationToken.None));

        Assert.Equal(AuthConflictReason.PlanNotAvailable, exception.Reason);
        Assert.Null(await Accounts.FindByEmailAsync(request.Email, CancellationToken.None));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM tenants WHERE slug = @s", ("s", request.BusinessSlug)));
    }

    [Fact]
    public async Task ProvisionAsync_Cancelled_DoesNotCreateAnything()
    {
        var request = NewRequest();
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Provisioner.ProvisionAsync(request, cancellation.Token));

        Assert.Null(await Accounts.FindByEmailAsync(request.Email, CancellationToken.None));
    }

    [Fact]
    public async Task ProvisionAsync_ConcurrentRegistrationsOfTheSameEmail_CreateExactlyOneIdentityAndBusiness()
    {
        var email = $"concurrente-{Unique()}@example.com";
        var requests = Enumerable.Range(0, 8).Select(_ => NewRequest(email: email)).ToArray();

        var outcomes = await Task.WhenAll(requests.Select(async Task<(ProvisionedBusiness? Result, AuthConflictException? Conflict)> (request) =>
        {
            try
            {
                return (await Provisioner.ProvisionAsync(request, CancellationToken.None), null);
            }
            catch (AuthConflictException exception)
            {
                return (null, exception);
            }
        }));

        var winners = outcomes.Where(o => o.Result is not null).ToArray();
        tenants.AddRange(winners.Select(w => w.Result!.TenantId));
        accountIds.AddRange(winners.Select(w => w.Result!.AccountId));
        Assert.Single(winners);
        Assert.All(outcomes.Where(o => o.Conflict is not null), o => Assert.Equal(AuthConflictReason.EmailAlreadyRegistered, o.Conflict!.Reason));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM auth_accounts WHERE email_normalized = @e", ("e", email)));
        // Ningún negocio huérfano: solo existe el del ganador.
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM tenants WHERE slug = ANY(@s)", ("s", requests.Select(r => r.BusinessSlug).ToArray())));
    }

    // ---------- Identidad y membresías ----------

    [Fact]
    public async Task FindByEmailAsync_IsCaseInsensitiveAndUnknownEmailReturnsNull()
    {
        var request = NewRequest(email: $"Mixto-{Unique()}@Example.com");
        await ProvisionAsync(request);

        Assert.NotNull(await Accounts.FindByEmailAsync(EmailAddress.Parse(request.Email.Value.ToUpperInvariant()), CancellationToken.None));
        Assert.Null(await Accounts.FindByEmailAsync(EmailAddress.Parse($"nadie-{Unique()}@example.com"), CancellationToken.None));
    }

    [Fact]
    public async Task OneAccount_CanBelongToTwoTenantsWithIndependentRolesAndStatus()
    {
        var request = NewRequest();
        var first = await ProvisionAsync(request);
        var secondMembership = await AddMembershipAsync(first.AccountId, request.Email.Value, "user", isActive: false);

        var memberships = await Accounts.ListMembershipsAsync(first.AccountId, CancellationToken.None);

        Assert.Equal(2, memberships.Count);
        var owner = Assert.Single(memberships, m => m.MembershipId == first.MembershipId);
        var employee = Assert.Single(memberships, m => m.MembershipId == secondMembership);
        Assert.Equal((MembershipRole.Owner, true), (owner.Role, owner.IsActive));
        Assert.Equal((MembershipRole.User, false), (employee.Role, employee.IsActive));
        Assert.NotEqual(owner.TenantId, employee.TenantId);

        Assert.Equal(AuthorizationDecision.Allowed,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(first.AccountId, owner.TenantId, CancellationToken.None)));
        Assert.Equal(AuthorizationDecision.MembershipInactive,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(first.AccountId, employee.TenantId, CancellationToken.None)));
    }

    [Fact]
    public async Task DuplicateMembershipOfTheSameAccountInTheSameTenant_IsRejected()
    {
        var request = NewRequest();
        var business = await ProvisionAsync(request);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            AddMembershipAsync(business.AccountId, request.Email.Value, "admin", tenantId: business.TenantId));

        Assert.Equal("23505", exception.SqlState);
    }

    [Fact]
    public async Task ListMembershipsAsync_NeverReturnsAnotherAccountsMemberships()
    {
        var mine = NewRequest();
        var theirs = NewRequest();
        var mineBusiness = await ProvisionAsync(mine);
        var theirBusiness = await ProvisionAsync(theirs);
        await AddMembershipAsync(theirBusiness.AccountId, theirs.Email.Value, "admin");

        var memberships = await Accounts.ListMembershipsAsync(mineBusiness.AccountId, CancellationToken.None);

        Assert.Equal(mineBusiness.MembershipId, Assert.Single(memberships).MembershipId);
        Assert.Empty(await Accounts.ListMembershipsAsync(Guid.NewGuid(), CancellationToken.None));
        Assert.Null(await Accounts.ResolveMembershipAsync(mineBusiness.AccountId, theirBusiness.TenantId, CancellationToken.None));
    }

    [Fact]
    public async Task InvalidAccountTenantCombinations_AreRejectedOrResolveToNothing()
    {
        var mine = NewRequest();
        var other = NewRequest();
        var mineBusiness = await ProvisionAsync(mine);
        var otherBusiness = await ProvisionAsync(other);

        // La membresía debe llevar el correo de su cuenta.
        var mismatch = await Assert.ThrowsAsync<PostgresException>(() =>
            AddMembershipAsync(mineBusiness.AccountId, other.Email.Value, "user"));
        Assert.Equal("23514", mismatch.SqlState);
        // Cuenta inexistente.
        var missing = await Assert.ThrowsAsync<PostgresException>(() =>
            AddMembershipAsync(Guid.NewGuid(), mine.Email.Value, "user"));
        Assert.Contains(missing.SqlState, new[] { "23514", "23503" });
        // Rol fuera del catálogo.
        var role = await Assert.ThrowsAsync<PostgresException>(() =>
            AddMembershipAsync(otherBusiness.AccountId, other.Email.Value, "superadmin"));
        Assert.Equal("23514", role.SqlState);

        Assert.Null(await Accounts.ResolveMembershipAsync(Guid.NewGuid(), mineBusiness.TenantId, CancellationToken.None));
        Assert.Null(await Accounts.ResolveMembershipAsync(mineBusiness.AccountId, Guid.NewGuid(), CancellationToken.None));
        await Assert.ThrowsAsync<AuthValidationException>(() => Accounts.ResolveMembershipAsync(Guid.Empty, Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task Authorization_FailsClosedForDisabledAccountsUnverifiedEmailSuspendedTenantsAndInactiveMemberships()
    {
        var verified = NewRequest();
        var business = await ProvisionAsync(verified);
        var unverified = await ProvisionAsync(NewRequest(verifiedAt: null) with { EmailVerifiedAt = null });

        // Correo sin verificar.
        Assert.Equal(AuthorizationDecision.EmailNotVerified,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(unverified.AccountId, unverified.TenantId, CancellationToken.None)));

        // Negocio suspendido.
        await AdminDatabase.ExecuteAsync(null, "UPDATE tenants SET status = 'suspended' WHERE id = @t", ("t", business.TenantId));
        Assert.Equal(AuthorizationDecision.TenantSuspended,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(business.AccountId, business.TenantId, CancellationToken.None)));
        await AdminDatabase.ExecuteAsync(null, "UPDATE tenants SET status = 'active' WHERE id = @t", ("t", business.TenantId));

        // Membresía inactiva.
        await AdminDatabase.ExecuteAsync(null, "UPDATE users SET is_active = FALSE WHERE id = @id", ("id", business.MembershipId));
        Assert.Equal(AuthorizationDecision.MembershipInactive,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(business.AccountId, business.TenantId, CancellationToken.None)));
        await AdminDatabase.ExecuteAsync(null, "UPDATE users SET is_active = TRUE WHERE id = @id", ("id", business.MembershipId));

        // Cuenta deshabilitada: prevalece sobre todo lo demás.
        await AdminDatabase.ExecuteAsync(null, "UPDATE auth_accounts SET status = 'disabled' WHERE id = @id", ("id", business.AccountId));
        var account = await Accounts.FindByEmailAsync(verified.Email, CancellationToken.None);
        Assert.False(account!.IsActive);
        Assert.Equal(AuthorizationDecision.AccountDisabled,
            MembershipAuthorization.Evaluate(await Accounts.ResolveMembershipAsync(business.AccountId, business.TenantId, CancellationToken.None)));
    }

    [Fact]
    public async Task UnlinkedLegacyMembership_CannotAuthenticateNorResolve()
    {
        var tenant = await IsolatedTenantAsync();
        var legacyEmail = $"heredado-{Unique()}@example.com";
        var legacyId = Guid.NewGuid();
        await using (var scope = await TenantTransaction.BeginAsync(database.DataSource, tenant, CancellationToken.None))
        {
            await using var command = scope.CreateCommand("""
                INSERT INTO users (id, tenant_id, email, full_name, password_hash, email_verified, role)
                VALUES (@id, @t, @email, 'Heredado', 'hash-heredado-sin-cuenta', TRUE, 'owner')
                """);
            command.Parameters.AddWithValue("id", legacyId);
            command.Parameters.AddWithValue("t", tenant);
            command.Parameters.AddWithValue("email", legacyEmail);
            await command.ExecuteNonQueryAsync();
            await scope.CommitAsync(CancellationToken.None);
        }

        Assert.Null(await Accounts.FindByEmailAsync(EmailAddress.Parse(legacyEmail), CancellationToken.None));
        Assert.Null(await Accounts.ResolveMembershipAsync(Guid.NewGuid(), tenant, CancellationToken.None));
        Assert.Equal(AuthorizationDecision.NoMembership, MembershipAuthorization.Evaluate(null));

        // La función heredada no es ejecutable para la aplicación ni devuelve filas (el hash heredado no se expone).
        await using var connection = await database.DataSource.OpenConnectionAsync();
        var denied = await Assert.ThrowsAsync<PostgresException>(async () =>
            await new NpgsqlCommand("SELECT count(*) FROM auth_find_user_by_email(@e)", connection)
            {
                Parameters = { new NpgsqlParameter("e", legacyEmail) },
            }.ExecuteScalarAsync());
        Assert.Equal("42501", denied.SqlState);
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(null, "SELECT count(*) FROM auth_find_user_by_email(@e)", ("e", legacyEmail)));
    }

    [Fact]
    public async Task LinkedMembership_CannotKeepALegacyPasswordHash()
    {
        var request = NewRequest();
        var business = await ProvisionAsync(request);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            AdminDatabase.ExecuteAsync(null, "UPDATE users SET password_hash = 'segunda-fuente' WHERE id = @id", ("id", business.MembershipId)));

        Assert.Equal("23514", exception.SqlState);
    }

    [Fact]
    public async Task AccountEmail_CannotBeChanged()
    {
        var request = NewRequest();
        var business = await ProvisionAsync(request);

        var exception = await Assert.ThrowsAsync<PostgresException>(() =>
            AdminDatabase.ExecuteAsync(null, "UPDATE auth_accounts SET email = 'otro@example.com' WHERE id = @id", ("id", business.AccountId)));

        Assert.Equal("23514", exception.SqlState);
    }

    // ---------- Permisos y RLS ----------

    [Fact]
    public async Task ApplicationRole_CannotAccessCredentialTableDirectly()
    {
        await using var connection = await database.DataSource.OpenConnectionAsync();
        foreach (var sql in new[]
                 {
                     "SELECT count(*) FROM auth_accounts",
                     "SELECT password_hash FROM auth_accounts LIMIT 1",
                     "INSERT INTO auth_accounts (email) VALUES ('directo@example.com')",
                     "UPDATE auth_accounts SET status = 'active'",
                     "DELETE FROM auth_accounts",
                 })
        {
            var exception = await Assert.ThrowsAsync<PostgresException>(async () =>
                await new NpgsqlCommand(sql, connection).ExecuteNonQueryAsync());
            Assert.Equal("42501", exception.SqlState);
        }
    }

    [Fact]
    public async Task TenantData_RemainsIsolatedByRowLevelSecurity()
    {
        var first = await ProvisionAsync(NewRequest());
        var second = await ProvisionAsync(NewRequest());

        foreach (var (viewer, foreign) in new[] { (first, second), (second, first) })
        {
            await using var scope = await TenantTransaction.BeginAsync(database.DataSource, viewer.TenantId, CancellationToken.None);
            foreach (var table in new[] { "users", "subscriptions" })
            {
                await using var command = scope.CreateCommand($"SELECT count(*) FROM {table} WHERE tenant_id = @foreign");
                command.Parameters.AddWithValue("foreign", foreign.TenantId);
                Assert.Equal(0L, await command.ExecuteScalarAsync());
            }

            await using var own = scope.CreateCommand("SELECT count(*) FROM users WHERE tenant_id = @own");
            own.Parameters.AddWithValue("own", viewer.TenantId);
            Assert.Equal(1L, await own.ExecuteScalarAsync());
        }
    }

    [Fact]
    public async Task Repositories_PropagateCancellation()
    {
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Accounts.FindByEmailAsync(EmailAddress.Parse("a@example.com"), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Accounts.ListMembershipsAsync(Guid.NewGuid(), cancellation.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Accounts.ResolveMembershipAsync(Guid.NewGuid(), Guid.NewGuid(), cancellation.Token));
    }
}
