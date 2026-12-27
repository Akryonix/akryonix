using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>
/// Migración 012 y almacén de identidades de Google sobre bases aisladas y desechables: cadena limpia 001-012,
/// actualización con datos, desafíos de un solo uso, vinculación única y carreras con el restablecimiento.
/// </summary>
[Trait("Category", "Integration")]
public class GoogleIdentityMigrationTests(MigrationTemplateFixture fixture) : IClassFixture<MigrationTemplateFixture>
{
    private static readonly string[] Functions =
    [
        "auth_google_create_login_challenge", "auth_google_create_link_challenge", "auth_google_login", "auth_google_link",
    ];

    private static int counter;

    private static string Hash() => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
        System.Text.Encoding.UTF8.GetBytes($"{Guid.NewGuid()}-{Interlocked.Increment(ref counter)}"))).ToLowerInvariant();

    private static DateTimeOffset Now => DateTimeOffset.UtcNow;

    /// <summary>Instante actual capturado una sola vez para que <c>expires_at - now</c> sea exactamente 5 minutos.</summary>
    private static DateTimeOffset Fresh(out DateTimeOffset at) => at = DateTimeOffset.UtcNow;

    private async Task<string> NewDatabaseAsync(int upTo = 12)
    {
        var database = await fixture.CreateDatabaseAsync();
        await AdminDatabase.ApplyMigrationsAsync(database, 9, upTo);
        return database;
    }

    private static NpgsqlDataSource DataSource(string database) =>
        NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(AdminDatabase.ApplicationConnectionString(database))
        {
            Pooling = false,
        }.ConnectionString);

    private sealed record Seed(Guid TenantId, Guid AccountId, Guid MembershipId);

    private static async Task<Seed> SeedAsync(string database, bool verified = true, string accountStatus = "active", int memberships = 1)
    {
        var account = Guid.NewGuid();
        var email = $"u{account:N}@example.test";
        await AdminDatabase.ExecuteAsync(database, $"""
            INSERT INTO auth_accounts (id, email, password_hash, email_verified_at, status)
                VALUES ('{account}', '{email}', 'hash-opaco', {(verified ? "NOW()" : "NULL")}, '{accountStatus}');
            """);
        Guid tenant = Guid.Empty, membership = Guid.Empty;
        for (var i = 0; i < memberships; i++)
        {
            tenant = Guid.NewGuid();
            membership = Guid.NewGuid();
            await AdminDatabase.ExecuteAsync(database, $"""
                INSERT INTO tenants (id, name, slug, status) VALUES ('{tenant}', 'Negocio', 's-{tenant:N}', 'active');
                INSERT INTO users (id, tenant_id, account_id, email, full_name, role, is_active)
                    VALUES ('{membership}', '{tenant}', '{account}', '{email}', 'Persona', 'owner', TRUE);
                """);
        }

        return new Seed(tenant, account, membership);
    }

    private static Task<string> EmailAsync(string database, Guid account) =>
        AdminDatabase.ScalarAsync<string>(database, "SELECT email_normalized FROM auth_accounts WHERE id = @a", ("a", account));

    private static Task Link(string database, Guid account, string subject) =>
        AdminDatabase.ExecuteAsync(database, "INSERT INTO auth_google_identities (account_id, subject) VALUES (@a, @s)", ("a", account), ("s", subject));

    private sealed record Ctx(PostgresGoogleIdentityStore Google, PostgresAuthSessionStore Sessions);

    private static Ctx Open(string database)
    {
        var source = DataSource(database);
        return new Ctx(new PostgresGoogleIdentityStore(source), new PostgresAuthSessionStore(source));
    }

    private static async Task<(string Challenge, string Nonce)> LoginChallengeAsync(Ctx ctx, DateTimeOffset? now = null)
    {
        var (c, n) = (Hash(), Hash());
        var at = now ?? Now;
        await ctx.Google.CreateLoginChallengeAsync(c, n, at, at.AddMinutes(5), default);
        return (c, n);
    }

    private static Task<SessionState?> Login(Ctx ctx, (string Challenge, string Nonce) ch, string subject, DateTimeOffset? now = null) =>
        ctx.Google.LoginAsync(ch.Challenge, ch.Nonce, subject, Hash(), now ?? Now, (now ?? Now).AddDays(7), default);

    private sealed record LinkContext(Seed Seed, SessionState Session, string Challenge, string Nonce, long Version);

    private static async Task<LinkContext> LinkContextAsync(string database, Ctx ctx, Seed? seed = null)
    {
        seed ??= await SeedAsync(database);
        var version = await AdminDatabase.ScalarAsync<long>(database, "SELECT credential_version FROM auth_accounts WHERE id = @a", ("a", seed.AccountId));
        var session = (await ctx.Sessions.CreateAsync(seed.AccountId, version, Hash(), Now, Now.AddDays(7), seed.TenantId, default))!;
        var (c, n) = (Hash(), Hash());
        Assert.Equal(GoogleLinkChallengeStatus.Created,
            await ctx.Google.CreateLinkChallengeAsync(session.SessionId, seed.AccountId, c, n, Fresh(out var at1), at1.AddMinutes(5), default));
        return new LinkContext(seed, session, c, n, version);
    }

    private static Task<GoogleLinkStatus> LinkAsync(string database, Ctx ctx, LinkContext l, string subject, string? email = null, long? version = null) =>
        ctx.Google.LinkAsync(l.Challenge, l.Nonce, l.Session.SessionId, l.Seed.AccountId, version ?? l.Version, subject,
            email ?? EmailAsync(database, l.Seed.AccountId).GetAwaiter().GetResult(), Now, default);

    // ---------- Migración ----------

    [Fact]
    public async Task Migrations001To012_OnCleanDatabase_CreateSecureObjectsAndKeepFencing()
    {
        var database = await NewDatabaseAsync();

        foreach (var table in new[] { "auth_google_identities", "auth_google_challenges" })
        {
            Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
                $"SELECT count(*) FROM pg_tables WHERE tablename = '{table}' AND tableowner = 'akryonix_owner' AND rowsecurity"));
            Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, $"SELECT count(*) FROM pg_policies WHERE tablename = '{table}'"));
            await using var app = new NpgsqlConnection(AdminDatabase.ApplicationConnectionString(database));
            await app.OpenAsync();
            var denied = await Assert.ThrowsAsync<PostgresException>(async () =>
                await new NpgsqlCommand($"SELECT count(*) FROM {table}", app).ExecuteScalarAsync());
            Assert.Equal("42501", denied.SqlState);
        }

        foreach (var function in Functions)
        {
            Assert.True(await AdminDatabase.ScalarAsync<bool>(database, $"""
                SELECT p.prosecdef AND p.proconfig = ARRAY['search_path=pg_catalog, public, pg_temp']
                       AND NOT has_function_privilege('public', p.oid, 'EXECUTE')
                       AND has_function_privilege('akryonix_app', p.oid, 'EXECUTE')
                       AND pg_get_userbyid(p.proowner) = 'akryonix_owner'
                FROM pg_proc p WHERE p.proname = '{function}'
                """));
        }

        // El control de versión de credencial de 011 se conserva: la creación sin control sigue vedada a la aplicación.
        Assert.False(await AdminDatabase.ScalarAsync<bool>(database,
            "SELECT has_function_privilege('akryonix_app', p.oid, 'EXECUTE') FROM pg_proc p WHERE p.proname = 'auth_create_session'"));
    }

    [Fact]
    public async Task Migration012_PopulatedUpgrade_PreservesDataAndCreatesNoGoogleRows()
    {
        var database = await NewDatabaseAsync(upTo: 11);
        var seed = await SeedAsync(database);
        var ctx = Open(database);
        var session = await ctx.Sessions.CreateAsync(seed.AccountId, 1, Hash(), Now, Now.AddDays(7), seed.TenantId, default);
        await AdminDatabase.ExecuteAsync(database, """
            INSERT INTO user_identities (tenant_id, user_id, provider, provider_user_id)
            SELECT tenant_id, id, 'google', 'legacy-sub' FROM users LIMIT 1
            """);

        await AdminDatabase.ApplyMigrationsAsync(database, 12, 12);

        Assert.NotNull(session);
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_accounts"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions WHERE revoked_at IS NULL"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM user_identities WHERE provider_user_id = 'legacy-sub'"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_challenges"));
        // Una identidad heredada no autoriza el inicio de sesión: solo cuentan las vinculaciones nuevas.
        var ch = await LoginChallengeAsync(ctx);
        Assert.Null(await Login(ctx, ch, "legacy-sub"));
    }

    [Fact]
    public async Task Constraints_RejectDuplicatesPlaintextAndOverlongChallenges()
    {
        var database = await NewDatabaseAsync();
        var a = await SeedAsync(database);
        var b = await SeedAsync(database);
        await Link(database, a.AccountId, "sub-x");

        var sameSubject = await Assert.ThrowsAsync<PostgresException>(() => Link(database, b.AccountId, "sub-x"));
        var secondForAccount = await Assert.ThrowsAsync<PostgresException>(() => Link(database, a.AccountId, "sub-y"));
        var plaintext = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "INSERT INTO auth_google_challenges (challenge_hash, nonce_hash, purpose, expires_at) VALUES ('texto-claro', @n, 'login', NOW() + INTERVAL '1 minute')", ("n", Hash())));
        var tooLong = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ExecuteAsync(database,
            "INSERT INTO auth_google_challenges (challenge_hash, nonce_hash, purpose, expires_at) VALUES (@c, @n, 'login', NOW() + INTERVAL '1 hour')", ("c", Hash()), ("n", Hash())));

        Assert.All([sameSubject, secondForAccount], e => Assert.Equal("23505", e.SqlState));
        Assert.All([plaintext, tooLong], e => Assert.Equal("23514", e.SqlState));
    }

    // ---------- Inicio de sesión ----------

    [Fact]
    public async Task Login_LinkedAccount_CreatesSessionAndConsumesChallengeOnce()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        await Link(database, seed.AccountId, "sub-1");
        var ctx = Open(database);
        var ch = await LoginChallengeAsync(ctx);

        var state = await Login(ctx, ch, "sub-1");
        var again = await Login(ctx, ch, "sub-1");

        Assert.NotNull(state);
        Assert.Equal(seed.AccountId, state.AccountId);
        Assert.Equal(seed.TenantId, state.TenantId);
        Assert.Equal(seed.MembershipId, state.MembershipId);
        Assert.Null(again);
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task Login_UnknownSubject_CreatesNothingAndStillConsumesTheChallenge()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        var ctx = Open(database);
        var ch = await LoginChallengeAsync(ctx);

        Assert.Null(await Login(ctx, ch, "sub-desconocido"));

        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_accounts"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_challenges WHERE consumed_at IS NOT NULL"));
        Assert.NotEqual(Guid.Empty, seed.AccountId);
    }

    [Fact]
    public async Task Login_WrongNonceExpiredAndUnknownChallenge_AreRejected()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        await Link(database, seed.AccountId, "sub-1");
        var ctx = Open(database);

        var wrong = await LoginChallengeAsync(ctx);
        Assert.Null(await ctx.Google.LoginAsync(wrong.Challenge, Hash(), "sub-1", Hash(), Now, Now.AddDays(7), default));
        Assert.Null(await Login(ctx, wrong, "sub-1"));

        var old = await LoginChallengeAsync(ctx, Now.AddMinutes(-10));
        Assert.Null(await Login(ctx, old, "sub-1"));

        Assert.Null(await Login(ctx, (Hash(), Hash()), "sub-1"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task Login_ConcurrentAttemptsWithTheSameChallenge_CreateExactlyOneSession()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        await Link(database, seed.AccountId, "sub-1");
        var ctx = Open(database);
        var ch = await LoginChallengeAsync(ctx);

        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Login(ctx, ch, "sub-1")));

        Assert.Equal(1, results.Count(r => r is not null));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task Login_DisabledOrUnverifiedAccount_IsDeniedWithoutSession()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var disabled = await SeedAsync(database, accountStatus: "disabled");
        var unverified = await SeedAsync(database, verified: false);
        await Link(database, disabled.AccountId, "sub-d");
        await Link(database, unverified.AccountId, "sub-u");

        Assert.Null(await Login(ctx, await LoginChallengeAsync(ctx), "sub-d"));
        Assert.Null(await Login(ctx, await LoginChallengeAsync(ctx), "sub-u"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_sessions"));
    }

    [Fact]
    public async Task Login_ZeroOneAndManyMemberships_SelectTenantOnlyWhenExactlyOne()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var zero = await SeedAsync(database, memberships: 0);
        var one = await SeedAsync(database);
        var many = await SeedAsync(database, memberships: 2);
        await Link(database, zero.AccountId, "sub-0");
        await Link(database, one.AccountId, "sub-1");
        await Link(database, many.AccountId, "sub-2");

        var s0 = await Login(ctx, await LoginChallengeAsync(ctx), "sub-0");
        var s1 = await Login(ctx, await LoginChallengeAsync(ctx), "sub-1");
        var s2 = await Login(ctx, await LoginChallengeAsync(ctx), "sub-2");

        Assert.Null(s0!.TenantId);
        Assert.Equal(one.TenantId, s1!.TenantId);
        Assert.Null(s2!.TenantId);
    }

    [Fact]
    public async Task Login_SubjectIsTheOnlyKey_ResolvesTheLinkedAccount()
    {
        var database = await NewDatabaseAsync();
        var seed = await SeedAsync(database);
        await Link(database, seed.AccountId, "sub-1");
        var ctx = Open(database);

        var state = await Login(ctx, await LoginChallengeAsync(ctx), "sub-1");

        Assert.Equal(seed.AccountId, state!.AccountId);
    }

    [Fact]
    public async Task Challenges_StoreOnlyHashes()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var ch = await LoginChallengeAsync(ctx);

        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database,
            "SELECT count(*) FROM auth_google_challenges WHERE challenge_hash = @c AND nonce_hash = @n AND length(challenge_hash) = 64",
            ("c", ch.Challenge), ("n", ch.Nonce)));
    }

    // ---------- Vinculación ----------

    [Fact]
    public async Task Link_Valid_StoresIdentityAndConsumesChallenge()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var l = await LinkContextAsync(database, ctx);

        Assert.Equal(GoogleLinkStatus.Linked, await LinkAsync(database, ctx, l, "sub-1"));
        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await LinkAsync(database, ctx, l, "sub-2"));

        Assert.Equal("sub-1", await AdminDatabase.ScalarAsync<string>(database, "SELECT subject FROM auth_google_identities WHERE account_id = @a", ("a", l.Seed.AccountId)));
        Assert.Equal(GoogleLinkChallengeStatus.AlreadyLinked,
            await ctx.Google.CreateLinkChallengeAsync(l.Session.SessionId, l.Seed.AccountId, Hash(), Hash(), Fresh(out var at2), at2.AddMinutes(5), default));
    }

    [Fact]
    public async Task Link_EmailMismatchAndStaleCredentialVersion_AreRejectedAndLinkNothing()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var l = await LinkContextAsync(database, ctx);

        Assert.Equal(GoogleLinkStatus.EmailMismatch, await LinkAsync(database, ctx, l, "sub-1", email: "otra@example.test"));
        Assert.Equal(GoogleLinkStatus.CredentialChanged, await LinkAsync(database, ctx, l, "sub-1", version: l.Version + 1));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
    }

    [Fact]
    public async Task Link_ChallengeFromAnotherAccountSessionOrPurpose_IsRejected()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var a = await LinkContextAsync(database, ctx);
        var b = await LinkContextAsync(database, ctx);
        var otherSession = (await ctx.Sessions.CreateAsync(a.Seed.AccountId, a.Version, Hash(), Now, Now.AddDays(7), a.Seed.TenantId, default))!;

        // Desafío de A con la cuenta y sesión de B.
        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await ctx.Google.LinkAsync(a.Challenge, a.Nonce, b.Session.SessionId, b.Seed.AccountId, b.Version, "s", await EmailAsync(database, b.Seed.AccountId), Now, default));
        // Misma cuenta, otra sesión.
        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await ctx.Google.LinkAsync(a.Challenge, a.Nonce, otherSession.SessionId, a.Seed.AccountId, a.Version, "s", await EmailAsync(database, a.Seed.AccountId), Now, default));
        // Un desafío de inicio de sesión no sirve para vincular.
        var login = await LoginChallengeAsync(ctx);
        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await ctx.Google.LinkAsync(login.Challenge, login.Nonce, a.Session.SessionId, a.Seed.AccountId, a.Version, "s", await EmailAsync(database, a.Seed.AccountId), Now, default));
        // Un desafío de vinculación no sirve para iniciar sesión.
        await Link(database, b.Seed.AccountId, "sub-b");
        Assert.Null(await Login(ctx, (b.Challenge, b.Nonce), "sub-b"));

        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
    }

    [Fact]
    public async Task Link_ExpiredChallengeRevokedSessionAndIneligibleAccount_AreRejected()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);

        var expired = await LinkContextAsync(database, ctx);
        await AdminDatabase.ExecuteAsync(database,
            "UPDATE auth_google_challenges SET created_at = created_at - INTERVAL '10 minutes', expires_at = expires_at - INTERVAL '10 minutes' WHERE challenge_hash = @c", ("c", expired.Challenge));
        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await LinkAsync(database, ctx, expired, "s1"));

        var revoked = await LinkContextAsync(database, ctx);
        await ctx.Sessions.RevokeAsync(revoked.Session.SessionId, revoked.Seed.AccountId, Now, default);
        Assert.Equal(GoogleLinkStatus.SessionNotValid, await LinkAsync(database, ctx, revoked, "s2"));

        var disabled = await LinkContextAsync(database, ctx);
        await AdminDatabase.ExecuteAsync(database, "UPDATE auth_accounts SET status = 'disabled' WHERE id = @a", ("a", disabled.Seed.AccountId));
        Assert.NotEqual(GoogleLinkStatus.Linked, await LinkAsync(database, ctx, disabled, "s3"));

        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
    }

    [Fact]
    public async Task Link_SubjectAlreadyLinked_ReturnsConflictWithoutDetails()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var owner = await SeedAsync(database);
        await Link(database, owner.AccountId, "sub-1");
        var l = await LinkContextAsync(database, ctx);

        Assert.Equal(GoogleLinkStatus.Conflict, await LinkAsync(database, ctx, l, "sub-1"));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
    }

    [Fact]
    public async Task Link_ConcurrentAccountsForTheSameSubject_LinkExactlyOne()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var contenders = new List<LinkContext>();
        for (var i = 0; i < 4; i++)
        {
            contenders.Add(await LinkContextAsync(database, ctx));
        }

        var results = await Task.WhenAll(contenders.Select(c => LinkAsync(database, ctx, c, "sub-compartido")));

        Assert.Equal(1, results.Count(r => r == GoogleLinkStatus.Linked));
        Assert.Equal(3, results.Count(r => r == GoogleLinkStatus.Conflict));
        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities"));
    }

    [Fact]
    public async Task Link_ConcurrentWithPasswordReset_NeverLinksAfterTheCredentialChanged()
    {
        for (var round = 0; round < 5; round++)
        {
            var database = await NewDatabaseAsync();
            var ctx = Open(database);
            var l = await LinkContextAsync(database, ctx);
            await using var admin = await AdminDatabase.OpenAsync(database);

            var link = LinkAsync(database, ctx, l, "sub-1");
            var reset = AdminDatabase.ExecuteAsync(database,
                "UPDATE auth_accounts SET credential_version = credential_version + 1 WHERE id = @a", ("a", l.Seed.AccountId));
            await Task.WhenAll(link, reset);

            var linked = await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_google_identities");
            var status = await link;
            Assert.True(status is GoogleLinkStatus.Linked or GoogleLinkStatus.CredentialChanged);
            Assert.Equal(status == GoogleLinkStatus.Linked ? 1 : 0, linked);

            // Con la credencial ya cambiada, la versión anterior nunca vincula.
            var l2 = await LinkContextAsync(database, ctx, await SeedAsync(database));
            await AdminDatabase.ExecuteAsync(database, "UPDATE auth_accounts SET credential_version = credential_version + 1 WHERE id = @a", ("a", l2.Seed.AccountId));
            Assert.Equal(GoogleLinkStatus.CredentialChanged, await LinkAsync(database, ctx, l2, "sub-2"));
        }
    }

    [Fact]
    public async Task LinkChallenge_ForOtherAccountsSessionOrUnverifiedAccount_IsRefused()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var a = await LinkContextAsync(database, ctx);
        var other = await SeedAsync(database);

        Assert.Equal(GoogleLinkChallengeStatus.SessionNotEligible,
            await ctx.Google.CreateLinkChallengeAsync(a.Session.SessionId, other.AccountId, Hash(), Hash(), Fresh(out var at3), at3.AddMinutes(5), default));
        Assert.Equal(GoogleLinkChallengeStatus.SessionNotEligible,
            await ctx.Google.CreateLinkChallengeAsync(Guid.NewGuid(), a.Seed.AccountId, Hash(), Hash(), Fresh(out var at4), at4.AddMinutes(5), default));
    }

    [Fact]
    public async Task LinkChallenge_NewOneReplacesThePreviousUnconsumedOneOfTheSession()
    {
        var database = await NewDatabaseAsync();
        var ctx = Open(database);
        var l = await LinkContextAsync(database, ctx);

        var (c2, n2) = (Hash(), Hash());
        await ctx.Google.CreateLinkChallengeAsync(l.Session.SessionId, l.Seed.AccountId, c2, n2, Fresh(out var at5), at5.AddMinutes(5), default);

        Assert.Equal(GoogleLinkStatus.ChallengeInvalid, await LinkAsync(database, ctx, l, "sub-1"));
        var email = await EmailAsync(database, l.Seed.AccountId);
        Assert.Equal(GoogleLinkStatus.Linked,
            await ctx.Google.LinkAsync(c2, n2, l.Session.SessionId, l.Seed.AccountId, l.Version, "sub-1", email, Now, default));
    }
}
