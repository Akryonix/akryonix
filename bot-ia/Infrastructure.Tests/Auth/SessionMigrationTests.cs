using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Migración 010 y almacenes de sesión/tokens sobre bases aisladas y desechables (nunca la de desarrollo):
/// cadena limpia 001-011, actualizaciones con datos heredados, rotación atómica, reutilización,
/// concurrencia y revocación irreversible.
/// </summary>
[Trait("Category", "Integration")]
public class SessionMigrationTests(MigrationTemplateFixture fixture) : IClassFixture<MigrationTemplateFixture>
{
    private static readonly string[] SessionFunctions =
    [
        "auth_create_verified_session", "auth_get_login_account", "auth_get_session", "auth_rotate_refresh_token", "auth_select_tenant",
        "auth_revoke_session", "auth_issue_account_token", "auth_verify_email", "auth_reset_password",
        "auth_get_account_summary",
    ];

    private const long InitialCredentialVersion = 1;

    private static string Hash(char seed) => new(seed, 64);

    private static Task Sql(string database, string sql) => AdminDatabase.ExecuteAsync(database, sql);

    private async Task<string> NewDatabaseAsync(int upTo = 11)
    {
        var database = await fixture.CreateDatabaseAsync();
        await AdminDatabase.ApplyMigrationsAsync(database, 9, upTo);
        return database;
    }

    private sealed record Seed(Guid TenantId, Guid AccountId, Guid MembershipId);

    private static async Task<Seed> SeedAsync(
        string database,
        bool verified = true,
        string accountStatus = "active",
        bool membershipActive = true,
        string tenantStatus = "active")
    {
        var tenant = Guid.NewGuid();
        var account = Guid.NewGuid();
        var membership = Guid.NewGuid();
        var email = $"u{account:N}@example.test";
        await Sql(database, $"""
            INSERT INTO tenants (id, name, slug, status) VALUES ('{tenant}', 'Negocio', 's-{tenant:N}', '{tenantStatus}');
            INSERT INTO auth_accounts (id, email, password_hash, email_verified_at, status)
                VALUES ('{account}', '{email}', 'hash-opaco', {(verified ? "NOW()" : "NULL")}, '{accountStatus}');
            INSERT INTO users (id, tenant_id, account_id, email, full_name, role, is_active)
                VALUES ('{membership}', '{tenant}', '{account}', '{email}', 'Persona', 'owner', {membershipActive});
            """);
        return new Seed(tenant, account, membership);
    }

    // Sin agrupación de conexiones para que DROP DATABASE no encuentre conexiones abiertas al terminar.
    private static NpgsqlDataSource DataSource(string database) =>
        NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(AdminDatabase.ApplicationConnectionString(database))
        {
            Pooling = false,
        }.ConnectionString);

    private static PostgresAuthSessionStore Sessions(string database) => new(DataSource(database));

    private static PostgresAccountTokenStore Tokens(string database) => new(DataSource(database));

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    [Fact]
    public async Task Migrations001To011_OnCleanDatabase_CreateSecureObjects()
    {
        var database = await NewDatabaseAsync();

        foreach (var table in new[] { "auth_sessions", "auth_refresh_tokens", "auth_account_tokens" })
        {
            Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
                $"SELECT count(*) FROM pg_tables WHERE tablename = '{table}' AND tableowner = 'akryonix_owner' AND rowsecurity"));
            Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database,
                $"SELECT count(*) FROM pg_policies WHERE tablename = '{table}'"));

            await using var app = new NpgsqlConnection(AdminDatabase.ApplicationConnectionString(database));
            await app.OpenAsync();
            var denied = await Assert.ThrowsAsync<PostgresException>(async () =>
                await new NpgsqlCommand($"SELECT count(*) FROM {table}", app).ExecuteScalarAsync());
            Assert.Equal("42501", denied.SqlState);
        }

        foreach (var function in SessionFunctions)
        {
            Assert.True(await AdminDatabase.ScalarAsync<bool>(database, $"""
                SELECT p.prosecdef AND p.proconfig = ARRAY['search_path=pg_catalog, public, pg_temp']
                       AND NOT has_function_privilege('public', p.oid, 'EXECUTE')
                       AND has_function_privilege('akryonix_app', p.oid, 'EXECUTE')
                       AND pg_get_userbyid(p.proowner) = 'akryonix_owner'
                FROM pg_proc p WHERE p.proname = '{function}'
                """));
        }

        // Ningún texto plano posible: los hashes de token deben tener formato SHA-256 hexadecimal.
        var seed = await SeedAsync(database);
        var bad = await Assert.ThrowsAsync<PostgresException>(async () =>
            await Sessions(database).CreateAsync(seed.AccountId, InitialCredentialVersion, "token-en-claro", Now, Now.AddDays(7), null, default));
        Assert.Equal("23514", bad.SqlState);
    }

    [Fact]
    public async Task Migration011_PopulatedUpgrade_PreservesSessionAndDisablesUnfencedCreation()
    {
        var database = await NewDatabaseAsync(upTo: 10);
        var seed = await SeedAsync(database);
        var now = Now;
        await using var source = DataSource(database);
        await using var legacy = source.CreateCommand("""
            SELECT session_id FROM auth_create_session(@account, @hash, @now, @expires, NULL)
            """);
        legacy.Parameters.AddWithValue("account", seed.AccountId);
        legacy.Parameters.AddWithValue("hash", Hash('1'));
        legacy.Parameters.AddWithValue("now", now);
        legacy.Parameters.AddWithValue("expires", now.AddDays(7));
        var existing = Assert.IsType<Guid>(await legacy.ExecuteScalarAsync());
        var tokens = new PostgresAccountTokenStore(source);
        Assert.True(await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.ResetPassword,
            Hash('9'), now, now.AddMinutes(30), TimeSpan.Zero, default));

        await AdminDatabase.ApplyMigrationsAsync(database, 11, 11);

        legacy.Parameters["hash"].Value = Hash('2');
        var denied = await Assert.ThrowsAsync<PostgresException>(() => legacy.ExecuteScalarAsync());
        Assert.Equal(PostgresErrorCodes.InsufficientPrivilege, denied.SqlState);
        var sessions = new PostgresAuthSessionStore(source);
        Assert.NotNull(await sessions.GetAsync(existing, seed.AccountId, now, default));
        Assert.Equal(RefreshStatus.Rotated, (await sessions.RotateAsync(Hash('1'), Hash('3'), now, default)).Status);

        var reset = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ =>
            tokens.ResetPasswordAsync(Hash('9'), PasswordHash.FromOpaque("hash-de-reemplazo"), now, default)));
        Assert.Single(reset, succeeded => succeeded);
        Assert.Null(await sessions.GetAsync(existing, seed.AccountId, now, default));
        Assert.Null(await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion,
            Hash('4'), now, now.AddDays(7), null, default));
        Assert.NotNull(await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion + 1,
            Hash('4'), now, now.AddDays(7), null, default));
    }

    [Fact]
    public async Task Migration010_UpgradeFrom009_PreservesLegacyRecordsAndLegacyTokensStayInvalid()
    {
        var database = await NewDatabaseAsync(upTo: 9);
        var tenant = Guid.NewGuid();
        var user = Guid.NewGuid();
        await Sql(database, $"""
            INSERT INTO tenants (id, name, slug) VALUES ('{tenant}', 'Negocio', 'heredado');
            INSERT INTO users (id, tenant_id, email, full_name, password_hash, role)
                VALUES ('{user}', '{tenant}', 'heredado@example.com', 'Heredado', 'hash-heredado', 'owner');
            INSERT INTO user_sessions (tenant_id, user_id, refresh_token_hash, expires_at)
                VALUES ('{tenant}', '{user}', '{Hash('a')}', NOW() + INTERVAL '7 days');
            INSERT INTO auth_tokens (tenant_id, user_id, type, token_hash, expires_at)
                VALUES ('{tenant}', '{user}', 'verify_email', '{Hash('b')}', NOW() + INTERVAL '1 day');
            INSERT INTO invitations (tenant_id, email, role, token_hash, expires_at)
                VALUES ('{tenant}', 'n@example.com', 'user', '{Hash('c')}', NOW() + INTERVAL '2 days');
            """);
        var before = await AdminDatabase.ScalarAsync<string>(database, """
            SELECT (SELECT count(*) FROM users) || '/' || (SELECT count(*) FROM user_sessions) || '/' ||
                   (SELECT count(*) FROM auth_tokens) || '/' || (SELECT count(*) FROM invitations) || '/' ||
                   (SELECT count(*) FROM auth_accounts) || '/' || (SELECT count(*) FROM tenants)
            """);

        await AdminDatabase.ApplyMigrationsAsync(database, 10, 11);

        Assert.Equal(before, await AdminDatabase.ScalarAsync<string>(database, """
            SELECT (SELECT count(*) FROM users) || '/' || (SELECT count(*) FROM user_sessions) || '/' ||
                   (SELECT count(*) FROM auth_tokens) || '/' || (SELECT count(*) FROM invitations) || '/' ||
                   (SELECT count(*) FROM auth_accounts) || '/' || (SELECT count(*) FROM tenants)
            """));
        Assert.Equal(user, await AdminDatabase.ScalarAsync<Guid>(database, "SELECT id FROM users"));

        // Un refresh token heredado (hash válido en user_sessions) no sirve en el mecanismo nuevo.
        var rotation = await Sessions(database).RotateAsync(Hash('a'), Hash('d'), Now, default);
        Assert.Equal(RefreshStatus.Invalid, rotation.Status);

        // Un token heredado de verificación tampoco verifica nada ni existe cuenta que verificar.
        Assert.False(await Tokens(database).VerifyEmailAsync(Hash('b'), Now, default));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task CreateSession_WithIneligibleAccountOrMembership_ReturnsNull()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var unverified = await SeedAsync(database, verified: false);
        var disabled = await SeedAsync(database, accountStatus: "disabled");
        var inactive = await SeedAsync(database, membershipActive: false);
        var suspended = await SeedAsync(database, tenantStatus: "suspended");
        var healthy = await SeedAsync(database);

        Assert.Null(await sessions.CreateAsync(unverified.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), null, default));
        Assert.Null(await sessions.CreateAsync(disabled.AccountId, InitialCredentialVersion, Hash('2'), Now, Now.AddDays(7), null, default));
        Assert.Null(await sessions.CreateAsync(inactive.AccountId, InitialCredentialVersion, Hash('3'), Now, Now.AddDays(7), inactive.TenantId, default));
        Assert.Null(await sessions.CreateAsync(suspended.AccountId, InitialCredentialVersion, Hash('4'), Now, Now.AddDays(7), suspended.TenantId, default));
        // Un negocio ajeno a la cuenta nunca es elegible.
        Assert.Null(await sessions.CreateAsync(healthy.AccountId, InitialCredentialVersion, Hash('5'), Now, Now.AddDays(7), inactive.TenantId, default));

        var ok = await sessions.CreateAsync(healthy.AccountId, InitialCredentialVersion, Hash('6'), Now, Now.AddDays(7), healthy.TenantId, default);
        Assert.NotNull(ok);
        Assert.Equal(healthy.MembershipId, ok.MembershipId);
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task Rotate_ConsumesOldTokenAndReplayRevokesTheWholeFamily()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), seed.TenantId, default);

        var first = await sessions.RotateAsync(Hash('1'), Hash('2'), Now, default);
        Assert.Equal(RefreshStatus.Rotated, first.Status);
        Assert.Equal(state!.SessionId, first.Session!.SessionId);

        // El token anterior ya fue consumido: reutilizarlo revoca la familia, incluido su reemplazo.
        var replay = await sessions.RotateAsync(Hash('1'), Hash('3'), Now, default);
        Assert.Equal(RefreshStatus.Replayed, replay.Status);
        var afterReplay = await sessions.RotateAsync(Hash('2'), Hash('4'), Now, default);
        Assert.Equal(RefreshStatus.Expired, afterReplay.Status);
        Assert.Null(await sessions.GetAsync(state.SessionId, seed.AccountId, Now, default));
        Assert.Equal("replay", await AdminDatabase.ScalarAsync<string>(database,
            $"SELECT revoked_reason FROM auth_sessions WHERE id = '{state.SessionId}'"));
    }

    [Fact]
    public async Task Rotate_ExpiredSessionOrDisabledAccount_IsRejected()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), null, default);

        // Vencimiento absoluto de la sesión.
        var expired = await sessions.RotateAsync(Hash('1'), Hash('2'), Now.AddDays(8), default);
        Assert.Equal(RefreshStatus.Expired, expired.Status);

        var other = await SeedAsync(database);
        await sessions.CreateAsync(other.AccountId, InitialCredentialVersion, Hash('3'), Now, Now.AddDays(7), null, default);
        await Sql(database, $"UPDATE auth_accounts SET status = 'disabled' WHERE id = '{other.AccountId}'");
        var denied = await sessions.RotateAsync(Hash('3'), Hash('4'), Now, default);
        Assert.Equal(RefreshStatus.Denied, denied.Status);
        Assert.Null(await sessions.GetAsync(state!.SessionId, seed.AccountId, Now.AddDays(8), default));
    }

    [Fact]
    public async Task Rotate_WhenMembershipBecomesIneligible_DropsTenantSelection()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), seed.TenantId, default);
        await Sql(database, $"UPDATE users SET is_active = FALSE WHERE id = '{seed.MembershipId}'");

        var rotation = await sessions.RotateAsync(Hash('1'), Hash('2'), Now, default);

        Assert.Equal(RefreshStatus.Rotated, rotation.Status);
        Assert.Null(rotation.Session!.TenantId);
        Assert.Null(rotation.Session.MembershipId);
        Assert.Equal(1, rotation.Session.SelectionVersion);
    }

    [Fact]
    public async Task Rotate_EightConcurrentRequestsWithTheSameToken_IssueExactlyOneReplacement()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), null, default);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(index =>
            Task.Run(() => sessions.RotateAsync(Hash('1'), Hash("abcdef02"[index]), Now, default))));

        Assert.Equal(1, results.Count(result => result.Status == RefreshStatus.Rotated));
        // Los demás ven el token consumido (reutilización) o la familia ya revocada: ninguno obtiene reemplazo.
        Assert.True(results.Count(result => result.Status == RefreshStatus.Replayed) >= 1);
        Assert.All(
            results.Where(result => result.Status != RefreshStatus.Rotated),
            result => Assert.True(result.Status is RefreshStatus.Replayed or RefreshStatus.Expired));
        // Como mucho un refresh token vigente por sesión, y la reutilización dejó la familia revocada.
        Assert.True(await AdminDatabase.ScalarAsync<long>(database,
            $"SELECT count(*) FROM auth_refresh_tokens WHERE session_id = '{state!.SessionId}' AND consumed_at IS NULL") <= 1);
        Assert.NotNull(await AdminDatabase.ScalarAsync<DateTime?>(database,
            $"SELECT revoked_at FROM auth_sessions WHERE id = '{state.SessionId}'"));
    }

    [Fact]
    public async Task RefreshRacingWithLogoutAndPasswordReset_NeverResurrectsTheSession()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var tokens = Tokens(database);

        for (var round = 0; round < 12; round++)
        {
            var seed = await SeedAsync(database);
            var current = $"{round:x2}" + new string('a', 62);
            var replacement = $"{round:x2}" + new string('b', 62);
            var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, current, Now, Now.AddDays(7), null, default);
            var resetToken = $"{round:x2}" + new string('c', 62);
            Assert.True(await tokens.IssueAsync(
                seed.AccountId, AccountTokenPurpose.ResetPassword, resetToken, Now, Now.AddMinutes(30), TimeSpan.Zero, default));

            var rotate = Task.Run(() => sessions.RotateAsync(current, replacement, Now, default));
            var racer = round % 2 == 0
                ? Task.Run(async () => await sessions.RevokeAsync(state!.SessionId, seed.AccountId, Now, default))
                : Task.Run(async () => await tokens.ResetPasswordAsync(
                    resetToken, PasswordHash.FromOpaque("nuevo-hash-opaco"), Now, default));
            await Task.WhenAll(rotate, racer);

            // Sin importar el orden, la sesión termina revocada y no hay forma de que vuelva a estar vigente.
            Assert.Null(await sessions.GetAsync(state!.SessionId, seed.AccountId, Now, default));
            var later = await sessions.RotateAsync(replacement, $"{round:x2}" + new string('d', 62), Now, default);
            Assert.NotEqual(RefreshStatus.Rotated, later.Status);
        }
    }

    [Fact]
    public async Task RevokedSession_CannotBeUnrevoked()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), null, default);
        Assert.True(await sessions.RevokeAsync(state!.SessionId, seed.AccountId, Now, default));
        Assert.False(await sessions.RevokeAsync(state.SessionId, seed.AccountId, Now, default));

        var exception = await Assert.ThrowsAsync<PostgresException>(() => Sql(database,
            $"UPDATE auth_sessions SET revoked_at = NULL, revoked_reason = NULL WHERE id = '{state.SessionId}'"));
        Assert.Equal("23514", exception.SqlState);
    }

    [Fact]
    public async Task SelectTenant_ValidatesMembershipAndInvalidatesPreviousSelection()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var seed = await SeedAsync(database);
        var foreign = await SeedAsync(database);
        var second = Guid.NewGuid();
        await Sql(database, $"""
            INSERT INTO users (id, tenant_id, account_id, email, full_name, role)
            SELECT '{second}', '{foreign.TenantId}', '{seed.AccountId}', email, 'Segunda', 'admin'
            FROM auth_accounts WHERE id = '{seed.AccountId}'
            """);
        var state = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), seed.TenantId, default);

        var selected = await sessions.SelectTenantAsync(state!.SessionId, seed.AccountId, foreign.TenantId, Now, default);
        Assert.Equal(second, selected!.MembershipId);
        Assert.Equal(1, selected.SelectionVersion);

        // Cuenta ajena a la sesión o negocio sin membresía: sin efecto.
        Assert.Null(await sessions.SelectTenantAsync(state.SessionId, foreign.AccountId, foreign.TenantId, Now, default));
        Assert.Null(await sessions.SelectTenantAsync(state.SessionId, seed.AccountId, Guid.NewGuid(), Now, default));
        var current = await sessions.GetAsync(state.SessionId, seed.AccountId, Now, default);
        Assert.Equal(1, current!.SelectionVersion);
        Assert.Equal(foreign.TenantId, current.TenantId);
    }

    [Fact]
    public async Task AccountTokens_AreSingleUseExpireAndSupersedeThePendingOne()
    {
        var database = await NewDatabaseAsync();
        var tokens = Tokens(database);
        var seed = await SeedAsync(database, verified: false);

        Assert.True(await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.VerifyEmail, Hash('1'), Now, Now.AddHours(24), TimeSpan.FromSeconds(60), default));
        // Dentro del intervalo mínimo no se emite otro token.
        Assert.False(await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.VerifyEmail, Hash('2'), Now, Now.AddHours(24), TimeSpan.FromSeconds(60), default));
        // Superado el intervalo, el nuevo token sustituye al pendiente.
        Assert.True(await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.VerifyEmail, Hash('3'), Now.AddMinutes(2), Now.AddHours(24), TimeSpan.FromSeconds(60), default));
        Assert.False(await tokens.VerifyEmailAsync(Hash('1'), Now.AddMinutes(3), default));
        Assert.False(await tokens.VerifyEmailAsync(Hash('9'), Now.AddMinutes(3), default));

        // Vencido tras 24 h.
        Assert.False(await tokens.VerifyEmailAsync(Hash('3'), Now.AddHours(25), default));
        Assert.True(await tokens.VerifyEmailAsync(Hash('3'), Now.AddHours(1), default));
        Assert.False(await tokens.VerifyEmailAsync(Hash('3'), Now.AddHours(1), default));
        Assert.NotNull(await AdminDatabase.ScalarAsync<DateTime?>(database,
            $"SELECT email_verified_at FROM auth_accounts WHERE id = '{seed.AccountId}'"));
    }

    [Fact]
    public async Task VerifyEmail_EightConcurrentConsumers_OnlyOneSucceeds()
    {
        var database = await NewDatabaseAsync();
        var tokens = Tokens(database);
        var seed = await SeedAsync(database, verified: false);
        await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.VerifyEmail, Hash('1'), Now, Now.AddHours(24), TimeSpan.Zero, default);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            Task.Run(() => tokens.VerifyEmailAsync(Hash('1'), Now, default))));

        Assert.Equal(1, results.Count(result => result));
    }

    [Fact]
    public async Task ResetPassword_ChangesHashRevokesEverySessionAndConsumesTheToken()
    {
        var database = await NewDatabaseAsync();
        var sessions = Sessions(database);
        var tokens = Tokens(database);
        var seed = await SeedAsync(database);
        var first = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('1'), Now, Now.AddDays(7), seed.TenantId, default);
        var second = await sessions.CreateAsync(seed.AccountId, InitialCredentialVersion, Hash('2'), Now, Now.AddDays(7), null, default);
        await tokens.IssueAsync(seed.AccountId, AccountTokenPurpose.ResetPassword, Hash('9'), Now, Now.AddMinutes(30), TimeSpan.Zero, default);

        // Vencido a los 30 minutos: no cambia nada.
        Assert.False(await tokens.ResetPasswordAsync(Hash('9'), PasswordHash.FromOpaque("hash-nuevo"), Now.AddMinutes(31), default));
        Assert.NotNull(await sessions.GetAsync(first!.SessionId, seed.AccountId, Now, default));

        Assert.True(await tokens.ResetPasswordAsync(Hash('9'), PasswordHash.FromOpaque("hash-nuevo"), Now, default));
        Assert.False(await tokens.ResetPasswordAsync(Hash('9'), PasswordHash.FromOpaque("otro-hash"), Now, default));
        Assert.Null(await sessions.GetAsync(first.SessionId, seed.AccountId, Now, default));
        Assert.Null(await sessions.GetAsync(second!.SessionId, seed.AccountId, Now, default));
        Assert.Equal("hash-nuevo", await AdminDatabase.ScalarAsync<string>(database,
            $"SELECT password_hash FROM auth_accounts WHERE id = '{seed.AccountId}'"));
    }
}
