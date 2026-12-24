using Akryonix.BotIa.Core.Auth;
using Akryonix.BotIa.Infrastructure.Auth;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

/// <summary>Crea una vez una base aislada con las migraciones 001 a 008 y la usa como plantilla de cada prueba.</summary>
public sealed class MigrationTemplateFixture : IAsyncLifetime
{
    public string TemplateName { get; } = $"akryonix_b21_tpl_{Guid.NewGuid():N}";

    private readonly List<string> databases = [];

    public async Task InitializeAsync()
    {
        await AdminDatabase.ExecuteAsync("postgres", $"CREATE DATABASE {TemplateName}");
        databases.Add(TemplateName);
        await AdminDatabase.ApplyMigrationsAsync(TemplateName, 1, 8);
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"akryonix_b21_{Guid.NewGuid():N}";
        await AdminDatabase.ExecuteAsync("postgres", $"CREATE DATABASE {name} TEMPLATE {TemplateName}");
        databases.Add(name);
        return name;
    }

    public async Task DisposeAsync()
    {
        foreach (var name in databases.AsEnumerable().Reverse())
        {
            await AdminDatabase.ExecuteAsync("postgres", $"DROP DATABASE IF EXISTS {name} WITH (FORCE)");
        }
    }
}

/// <summary>
/// Pruebas de la migración 009 sobre bases aisladas y desechables (nunca la base de desarrollo): cadena 001-009 en
/// una base limpia, conservación de datos poblados de 008 y rechazo atómico ante correos ambiguos.
/// </summary>
[Trait("Category", "Integration")]
public class AuthMigrationTests(MigrationTemplateFixture fixture) : IClassFixture<MigrationTemplateFixture>
{
    private static readonly Guid TenantA = Guid.Parse("11111111-0000-4000-a000-000000000001");
    private static readonly Guid TenantB = Guid.Parse("11111111-0000-4000-a000-000000000002");
    private static readonly Guid OwnerA = Guid.Parse("22222222-0000-4000-a000-000000000001");
    private static readonly Guid StaffB = Guid.Parse("22222222-0000-4000-a000-000000000002");
    private static readonly Guid LegacyA = Guid.Parse("22222222-0000-4000-a000-000000000003");

    private static Task Sql(string database, string sql) => AdminDatabase.ExecuteAsync(database, sql);

    private static async Task SeedLegacyAsync(string database)
    {
        await Sql(database, $"""
            INSERT INTO tenants (id, name, slug) VALUES
                ('{TenantA}', 'Negocio A', 'negocio-a'), ('{TenantB}', 'Negocio B', 'negocio-b');
            INSERT INTO users (id, tenant_id, email, full_name, password_hash, email_verified, phone, country, role) VALUES
                ('{OwnerA}', '{TenantA}', 'Dueno@Example.com', 'Dueño A', 'hash-opaco-1', TRUE, '+593999', 'EC', 'owner'),
                ('{StaffB}', '{TenantB}', 'staff@example.com', 'Staff B', NULL, FALSE, NULL, NULL, 'user'),
                ('{LegacyA}', '{TenantA}', 'sin-correo-valido', 'Heredado', 'hash-heredado', FALSE, NULL, NULL, 'user');
            INSERT INTO user_identities (tenant_id, user_id, provider, provider_user_id)
                VALUES ('{TenantA}', '{OwnerA}', 'google', 'google-123');
            INSERT INTO user_sessions (tenant_id, user_id, refresh_token_hash, expires_at)
                VALUES ('{TenantA}', '{OwnerA}', 'sesion-hash-1', NOW() + INTERVAL '7 days');
            INSERT INTO auth_tokens (tenant_id, user_id, type, token_hash, expires_at)
                VALUES ('{TenantB}', '{StaffB}', 'verify_email', 'token-hash-1', NOW() + INTERVAL '1 day');
            INSERT INTO invitations (tenant_id, email, role, token_hash, invited_by, expires_at)
                VALUES ('{TenantA}', 'nuevo@example.com', 'user', 'invitacion-hash-1', '{OwnerA}', NOW() + INTERVAL '2 days');
            INSERT INTO channels (id, tenant_id, channel_type, external_account_id, encrypted_access_token)
                VALUES ('33333333-0000-4000-a000-000000000001', '{TenantA}', 'telegram', 'cuenta-mig', 'x');
            INSERT INTO contacts (id, tenant_id, channel_id, external_user_id, full_name)
                VALUES ('44444444-0000-4000-a000-000000000001', '{TenantA}', '33333333-0000-4000-a000-000000000001', '1', 'Cliente');
            INSERT INTO conversations (id, tenant_id, channel_id, contact_id, status, assigned_user_id)
                VALUES ('55555555-0000-4000-a000-000000000001', '{TenantA}', '33333333-0000-4000-a000-000000000001',
                        '44444444-0000-4000-a000-000000000001', 'human', '{OwnerA}');
            """);
    }

    [Fact]
    public async Task Migrations001To009_OnCleanDatabase_AreAppliedWithSecureObjects()
    {
        var database = await fixture.CreateDatabaseAsync();
        await AdminDatabase.ApplyMigrationsAsync(database, 9, 9);

        Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM pg_tables WHERE tablename = 'auth_accounts' AND tableowner = 'akryonix_owner' AND rowsecurity"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_accounts"));

        // Las funciones nuevas: SECURITY DEFINER, ruta de búsqueda fija, sin EXECUTE para PUBLIC y solo la app.
        await using var connection = await AdminDatabase.OpenAsync(database);
        await using var command = new NpgsqlCommand("""
            SELECT p.proname, p.prosecdef, array_to_string(p.proconfig, ','),
                   has_function_privilege('public', p.oid, 'EXECUTE'),
                   has_function_privilege('akryonix_app', p.oid, 'EXECUTE'),
                   pg_get_userbyid(p.proowner)
            FROM pg_proc p
            WHERE p.proname IN ('auth_get_account_by_email', 'auth_list_account_memberships',
                                'auth_resolve_membership', 'auth_provision_business_owner')
            """, connection);
        var seen = new List<string>();
        await using (var reader = await command.ExecuteReaderAsync())
        {
            while (await reader.ReadAsync())
            {
                seen.Add(reader.GetString(0));
                Assert.True(reader.GetBoolean(1));
                Assert.Equal("search_path=pg_catalog, public, pg_temp", reader.GetString(2));
                Assert.False(reader.GetBoolean(3));
                Assert.True(reader.GetBoolean(4));
                Assert.Equal("akryonix_owner", reader.GetString(5));
            }
        }

        Assert.Equal(4, seen.Count);

        // Funciones heredadas: sin ejecución para la aplicación.
        foreach (var legacy in new[]
                 {
                     "auth_find_user_by_email(text)", "auth_find_user_by_identity(text,text)", "auth_find_session(text)",
                     "auth_find_token(text,text)", "auth_find_invitation(text)",
                 })
        {
            Assert.False(await AdminDatabase.ScalarAsync<bool>(database, $"SELECT has_function_privilege('akryonix_app', '{legacy}', 'EXECUTE')"));
        }

        // El rol de aplicación no puede tocar la tabla de credenciales en una base recién migrada.
        await using var app = new NpgsqlConnection(AdminDatabase.ApplicationConnectionString(database));
        await app.OpenAsync();
        var denied = await Assert.ThrowsAsync<PostgresException>(async () =>
            await new NpgsqlCommand("SELECT count(*) FROM auth_accounts", app).ExecuteScalarAsync());
        Assert.Equal("42501", denied.SqlState);
    }

    [Fact]
    public async Task Migration009_WithPopulatedData_PreservesIdsReferencesAndMovesCredentials()
    {
        var database = await fixture.CreateDatabaseAsync();
        await SeedLegacyAsync(database);
        var usersBefore = await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM users");

        await AdminDatabase.ApplyMigrationsAsync(database, 9, 9);

        // Identificadores y tenants de las membresías intactos.
        Assert.Equal(usersBefore, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM users"));
        Assert.Equal(TenantA, await AdminDatabase.ScalarAsync<Guid>(database, $"SELECT tenant_id FROM users WHERE id = '{OwnerA}'"));
        Assert.Equal(TenantB, await AdminDatabase.ScalarAsync<Guid>(database, $"SELECT tenant_id FROM users WHERE id = '{StaffB}'"));

        // Referencias compuestas existentes intactas.
        foreach (var table in new[] { "user_identities", "user_sessions", "auth_tokens", "invitations", "conversations" })
        {
            Assert.Equal(1, await AdminDatabase.ScalarAsync<long>(database, $"SELECT count(*) FROM {table}"));
        }

        Assert.Equal(OwnerA, await AdminDatabase.ScalarAsync<Guid>(database, "SELECT assigned_user_id FROM conversations"));
        Assert.Equal(OwnerA, await AdminDatabase.ScalarAsync<Guid>(database, "SELECT user_id FROM user_sessions"));

        // Perfil conservado y credencial movida a la cuenta global (única fuente).
        Assert.Equal("+593999", await AdminDatabase.ScalarAsync<string>(database, $"SELECT phone FROM users WHERE id = '{OwnerA}'"));
        Assert.Equal("hash-opaco-1", await AdminDatabase.ScalarAsync<string>(database, "SELECT password_hash FROM auth_accounts WHERE email_normalized = 'dueno@example.com'"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM users WHERE account_id IS NOT NULL AND password_hash IS NOT NULL"));
        Assert.True(await AdminDatabase.ScalarAsync<bool>(database, "SELECT email_verified_at IS NOT NULL FROM auth_accounts WHERE email_normalized = 'dueno@example.com'"));
        Assert.True(await AdminDatabase.ScalarAsync<bool>(database, "SELECT email_verified_at IS NULL FROM auth_accounts WHERE email_normalized = 'staff@example.com'"));
        Assert.Equal(2, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_accounts"));

        // El registro heredado sin correo válido queda sin vincular y no puede autenticarse.
        Assert.True(await AdminDatabase.ScalarAsync<bool>(database, $"SELECT account_id IS NULL FROM users WHERE id = '{LegacyA}'"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_get_account_by_email('sin-correo-valido')"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM auth_find_user_by_email('dueno@example.com')"));

        // El correo ya no es único globalmente, pero sí por negocio.
        await Sql(database, $"INSERT INTO users (tenant_id, email, full_name) VALUES ('{TenantB}', 'dueno@example.com', 'Otra membresía')");
        var duplicate = await Assert.ThrowsAsync<PostgresException>(() =>
            Sql(database, $"INSERT INTO users (tenant_id, email, full_name) VALUES ('{TenantB}', 'DUENO@example.com', 'Repetida')"));
        Assert.Equal("23505", duplicate.SqlState);
    }

    [Fact]
    public async Task Migration009_WithAmbiguousNormalizedEmails_AbortsWithoutChanges()
    {
        var database = await fixture.CreateDatabaseAsync();
        await Sql(database, $"""
            INSERT INTO tenants (id, name, slug) VALUES ('{TenantA}', 'A', 'a'), ('{TenantB}', 'B', 'b');
            INSERT INTO users (tenant_id, email, full_name) VALUES
                ('{TenantA}', 'Dup@Example.com', 'Uno'), ('{TenantB}', 'dup@example.com ', 'Dos');
            """);

        var exception = await Assert.ThrowsAsync<PostgresException>(() => AdminDatabase.ApplyMigrationsAsync(database, 9, 9));

        Assert.Equal("23505", exception.SqlState);
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM pg_tables WHERE tablename = 'auth_accounts'"));
        Assert.Equal(0, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM information_schema.columns WHERE table_name = 'users' AND column_name = 'account_id'"));
        Assert.Equal(2, await AdminDatabase.ScalarAsync<long>(database, "SELECT count(*) FROM users"));
    }

    [Fact]
    public async Task Migration009_AppliedBeforeAndAfterRepositoryUse_RepositoriesWorkOnMigratedLegacyAccounts()
    {
        var database = await fixture.CreateDatabaseAsync();
        await SeedLegacyAsync(database);
        await AdminDatabase.ApplyMigrationsAsync(database, 9, 11);

        await using var dataSource = NpgsqlDataSource.Create(AdminDatabase.ApplicationConnectionString(database));
        var repository = new PostgresAuthAccountRepository(dataSource);

        var account = await repository.FindByEmailAsync(EmailAddress.Parse("DUENO@example.com"), CancellationToken.None);
        Assert.NotNull(account);
        Assert.Equal("hash-opaco-1", account.PasswordHash!.Reveal());
        var memberships = await repository.ListMembershipsAsync(account.Id, CancellationToken.None);
        Assert.Equal(OwnerA, Assert.Single(memberships).MembershipId);
        var state = await repository.ResolveMembershipAsync(account.Id, TenantA, CancellationToken.None);
        Assert.Equal(AuthorizationDecision.Allowed, MembershipAuthorization.Evaluate(state));
        Assert.Equal(AuthorizationDecision.NoMembership,
            MembershipAuthorization.Evaluate(await repository.ResolveMembershipAsync(account.Id, TenantB, CancellationToken.None)));

        var unverified = await repository.FindByEmailAsync(EmailAddress.Parse("staff@example.com"), CancellationToken.None);
        Assert.Equal(AuthorizationDecision.EmailNotVerified,
            MembershipAuthorization.Evaluate(await repository.ResolveMembershipAsync(unverified!.Id, TenantB, CancellationToken.None)));
    }
}
