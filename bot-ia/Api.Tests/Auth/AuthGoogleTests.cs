using System.Net;
using Akryonix.BotIa.Api.Tests.Auth;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace Akryonix.BotIa.Api.Tests;

/// <summary>Google Sign-In (validador y transporte falsos): login de cuentas vinculadas y vinculación explícita.</summary>
public class AuthGoogleTests(CustomWebApplicationFactory factory) : IClassFixture<CustomWebApplicationFactory>
{
    private static readonly Guid Sandbox = CustomWebApplicationFactory.SandboxTenantId;

    private WebApplicationFactory<Program> Enabled(Dictionary<string, string?>? extra = null) =>
        factory.WithWebHostBuilder(builder => builder.ConfigureAppConfiguration((_, configuration) =>
        {
            var values = new Dictionary<string, string?>
            {
                ["Auth:Google:Enabled"] = "true",
                ["Auth:Google:ClientId"] = "cliente-de-prueba.apps.googleusercontent.com",
            };
            foreach (var pair in extra ?? [])
            {
                values[pair.Key] = pair.Value;
            }

            configuration.AddInMemoryCollection(values);
        }));

    private sealed record Challenge(string Id, string Nonce);

    private Task<Challenge> NewChallengeAsync(HttpClient client, string path = "/api/auth/google/challenge", string? bearer = null) =>
        NewChallengeAsync(factory, client, path, bearer);

    /// <summary>Pide un desafío y lo registra en la fábrica dueña, para que solo su limpieza lo borre.</summary>
    private static async Task<Challenge> NewChallengeAsync(CustomWebApplicationFactory owner, HttpClient client, string path = "/api/auth/google/challenge", string? bearer = null)
    {
        var response = await AuthApi.PostAsync(client, path, bearer: bearer);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using var body = await AuthApi.ReadAsync(response);
        Assert.Equal(300, body.RootElement.GetProperty("expires_in").GetInt32());
        var id = body.RootElement.GetProperty("challenge_id").GetString()!;
        owner.TrackGoogleChallenge(id);
        return new Challenge(id, body.RootElement.GetProperty("nonce").GetString()!);
    }

    private static string NewSubject() => $"google-sub-{Guid.NewGuid():N}";

    private async Task LinkDirectlyAsync(TestAccount account, string subject) =>
        await ApiAdminDatabase.ExecuteAsync(
            "INSERT INTO auth_google_identities (account_id, subject) VALUES (@a, @s)", ("a", account.AccountId), ("s", subject));

    private async Task<HttpResponseMessage> GoogleLoginAsync(HttpClient client, string subject, string email, bool verified = true, string? nonce = null, Challenge? challenge = null)
    {
        challenge ??= await NewChallengeAsync(client);
        var token = factory.Google.Issue(subject, email, nonce ?? challenge.Nonce, verified);
        return await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = challenge.Id, id_token = token });
    }

    // ---------- Configuración ----------

    [Fact]
    public async Task Google_ByDefaultOrMisconfigured_FailsClosedOnEveryEndpoint()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        using var normal = factory.CreateClient();
        var bearer = (await factory.LoginAsync(account, normal)).AccessToken;
        await using var emptyClient = Enabled(new() { ["Auth:Google:ClientId"] = "" });
        using var misconfigured = emptyClient.CreateClient();

        foreach (var client in new[] { normal, misconfigured })
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/google/challenge")).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = "x", id_token = "y" })).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/google/link/challenge", bearer: bearer)).StatusCode);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, (await AuthApi.PostAsync(client, "/api/auth/google/link", new { challenge_id = "x", id_token = "y", password = account.Password }, bearer)).StatusCode);
        }

        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_google_challenges WHERE created_at >= NOW() - INTERVAL '1 second' AND purpose = 'login' AND FALSE"));
    }

    [Fact]
    public async Task FactoryCleanup_DeletesOnlyItsOwnChallenges_EvenIfOthersAreConsumedOrExpired()
    {
        var first = new CustomWebApplicationFactory();
        var second = new CustomWebApplicationFactory();
        var secondDisposed = false;
        try
        {
            string Hex(string id) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(id))).ToLowerInvariant();
            Task<long> Count(string id) => ApiAdminDatabase.ScalarAsync<long>(
                "SELECT count(*) FROM auth_google_challenges WHERE challenge_hash = @h", ("h", Hex(id)));
            WebApplicationFactory<Program> Host(WebApplicationFactory<Program> f) => f.WithWebHostBuilder(builder =>
                builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    ["Auth:Google:Enabled"] = "true",
                    ["Auth:Google:ClientId"] = "cliente-de-prueba.apps.googleusercontent.com",
                })));

            await using var firstHost = Host(first);
            await using var secondHost = Host(second);
            using var firstClient = firstHost.CreateClient();
            using var secondClient = secondHost.CreateClient();
            var mine = await NewChallengeAsync(first, firstClient);
            var consumed = await NewChallengeAsync(second, secondClient);
            var expired = await NewChallengeAsync(second, secondClient);
            await ApiAdminDatabase.ExecuteAsync(
                "UPDATE auth_google_challenges SET consumed_at = NOW() WHERE challenge_hash = @h", ("h", Hex(consumed.Id)));
            await ApiAdminDatabase.ExecuteAsync(
                "UPDATE auth_google_challenges SET created_at = created_at - INTERVAL '10 minutes', expires_at = expires_at - INTERVAL '10 minutes' WHERE challenge_hash = @h", ("h", Hex(expired.Id)));

            first.Dispose();

            Assert.Equal(0, await Count(mine.Id));
            Assert.Equal(1, await Count(consumed.Id));
            Assert.Equal(1, await Count(expired.Id));

            second.Dispose();
            secondDisposed = true;
            Assert.Equal(0, await Count(consumed.Id));
            Assert.Equal(0, await Count(expired.Id));
        }
        finally
        {
            first.Dispose();
            if (!secondDisposed)
            {
                second.Dispose();
            }
        }
    }

    [Fact]
    public async Task Challenge_StoresOnlyHashesAndExpiresInFiveMinutes()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();

        var challenge = await NewChallengeAsync(client);

        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_google_challenges WHERE challenge_hash = @c OR nonce_hash = @n", ("c", challenge.Id), ("n", challenge.Nonce)));
        Assert.Equal(1, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_google_challenges WHERE challenge_hash = encode(sha256(convert_to(@c, 'UTF8')), 'hex') AND nonce_hash = encode(sha256(convert_to(@n, 'UTF8')), 'hex') AND expires_at - created_at = INTERVAL '5 minutes'",
            ("c", challenge.Id), ("n", challenge.Nonce)));
        Assert.NotEqual(challenge.Id, challenge.Nonce);
    }

    // ---------- Inicio de sesión ----------

    [Fact]
    public async Task Login_LinkedAccount_ReturnsTheStandardSessionAndAllExistingMechanismsApply()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(account, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();

        var response = await GoogleLoginAsync(client, subject, account.Email);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        using var body = await AuthApi.ReadAsync(response);
        var root = body.RootElement;
        Assert.Equal("Bearer", root.GetProperty("token_type").GetString());
        Assert.Equal(900, root.GetProperty("expires_in").GetInt32());
        Assert.Equal(Sandbox, root.GetProperty("tenant").GetProperty("tenant_id").GetGuid());
        Assert.False(root.GetProperty("tenant_selection_required").GetBoolean());
        var access = root.GetProperty("access_token").GetString()!;
        var refresh = root.GetProperty("refresh_token").GetString()!;
        Assert.DoesNotContain("id_token", await response.Content.ReadAsStringAsync());

        // JWT propio y autorización por negocio.
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.GetAsync(client, $"/api/tenants/{Sandbox}/bots", access)).StatusCode);
        // Refresh rotativo y reutilización.
        var rotated = await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = refresh });
        Assert.Equal(HttpStatusCode.OK, rotated.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/refresh", new { refresh_token = refresh })).StatusCode);
    }

    [Fact]
    public async Task Login_ThenLogout_RevokesTheGoogleSession()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(account, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();
        using var body = await AuthApi.ReadAsync(await GoogleLoginAsync(client, subject, account.Email));
        var access = body.RootElement.GetProperty("access_token").GetString()!;

        Assert.Equal(HttpStatusCode.NoContent, (await AuthApi.PostAsync(client, "/api/auth/logout", bearer: access)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.GetAsync(client, "/api/auth/me", access)).StatusCode);
    }

    [Fact]
    public async Task Login_ZeroOneAndManyEligibleMemberships_PreserveTenantSelectionRules()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();

        var none = await factory.CreateAccountAsync(await factory.CreateTenantAsync("suspended"));
        var noneSubject = NewSubject();
        await LinkDirectlyAsync(none, noneSubject);
        using var zero = await AuthApi.ReadAsync(await GoogleLoginAsync(client, noneSubject, none.Email));
        Assert.Empty(zero.RootElement.GetProperty("tenants").EnumerateArray());
        Assert.Equal(System.Text.Json.JsonValueKind.Null, zero.RootElement.GetProperty("tenant").ValueKind);

        var tenantA = await factory.CreateTenantAsync();
        var tenantB = await factory.CreateTenantAsync();
        var many = await factory.CreateAccountAsync(tenantA);
        await factory.CreateAccountAsync(tenantB, existingAccountId: many.AccountId, email: many.Email);
        var manySubject = NewSubject();
        await LinkDirectlyAsync(many, manySubject);
        using var multi = await AuthApi.ReadAsync(await GoogleLoginAsync(client, manySubject, many.Email));
        Assert.True(multi.RootElement.GetProperty("tenant_selection_required").GetBoolean());
        Assert.Equal(2, multi.RootElement.GetProperty("tenants").GetArrayLength());
        var accountOnly = multi.RootElement.GetProperty("access_token").GetString()!;
        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenantA}/bots", accountOnly)).StatusCode);
        var selected = await AuthApi.PostAsync(client, "/api/auth/select-tenant", new { tenant_id = tenantB }, accountOnly);
        Assert.Equal(HttpStatusCode.OK, selected.StatusCode);
    }

    [Fact]
    public async Task Login_AdminRole_AuthenticatesButStillCannotConfigure()
    {
        var tenant = await factory.CreateTenantAsync();
        var admin = await factory.CreateAccountAsync(tenant, "admin");
        var subject = NewSubject();
        await LinkDirectlyAsync(admin, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();
        using var body = await AuthApi.ReadAsync(await GoogleLoginAsync(client, subject, admin.Email));

        var access = body.RootElement.GetProperty("access_token").GetString()!;

        Assert.Equal(HttpStatusCode.Forbidden, (await AuthApi.GetAsync(client, $"/api/tenants/{tenant}/bots", access)).StatusCode);
    }

    [Fact]
    public async Task Login_UnknownSubjectWithMatchingEmail_IsRejectedAndNeverCreatesOrLinksAnything()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        await using var host = Enabled();
        using var client = host.CreateClient();
        var stranger = $"nuevo-{Guid.NewGuid():N}@example.test";
        var unknownSubject = NewSubject();

        var response = await GoogleLoginAsync(client, unknownSubject, account.Email);
        var other = await GoogleLoginAsync(client, NewSubject(), stranger);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);
        Assert.Equal(await response.Content.ReadAsStringAsync(), await other.Content.ReadAsStringAsync());
        // Conteos acotados a lo de esta prueba (la base compartida recibe escrituras de otras pruebas en paralelo).
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_accounts WHERE email_normalized = @e", ("e", stranger)));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM users WHERE email = @e", ("e", stranger)));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE subject = @s", ("s", unknownSubject)));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_sessions WHERE account_id = @a", ("a", account.AccountId)));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE account_id = @a", ("a", account.AccountId)));
    }

    [Fact]
    public async Task Login_InvalidTokensWrongNonceAndUnverifiedGoogleEmail_ReturnTheSameGeneric401()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(account, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();
        var responses = new List<HttpResponseMessage>
        {
            // Token que el validador rechaza (firma, emisor, audiencia, vigencia...).
            await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = (await NewChallengeAsync(client)).Id, id_token = "token-falso" }),
            // Correo de Google sin verificar.
            await GoogleLoginAsync(client, subject, account.Email, verified: false),
            // Nonce distinto al del desafío.
            await GoogleLoginAsync(client, subject, account.Email, nonce: OpaqueNonce()),
            // Desafío inexistente o con formato imposible.
            await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = OpaqueNonce(), id_token = factory.Google.Issue(subject, account.Email, OpaqueNonce()) }),
            await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = "x", id_token = "y" }),
            await AuthApi.PostAsync(client, "/api/auth/google/login", new { }),
        };

        Assert.All(responses, response => Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode));
        var bodies = new HashSet<string>();
        foreach (var response in responses)
        {
            bodies.Add(await response.Content.ReadAsStringAsync());
        }

        Assert.Single(bodies);
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_sessions WHERE account_id = @a", ("a", account.AccountId)));
    }

    private static string OpaqueNonce() => Akryonix.BotIa.Core.Auth.OpaqueToken.Generate().Reveal();

    [Fact]
    public async Task Challenge_WrongNonceBurnsIt_ReuseAndExpiryAreRejected()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(account, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();

        // Un primer intento con nonce incorrecto agota el desafío.
        var burned = await NewChallengeAsync(client);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GoogleLoginAsync(client, subject, account.Email, nonce: OpaqueNonce(), challenge: burned)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GoogleLoginAsync(client, subject, account.Email, challenge: burned)).StatusCode);

        // Reutilización tras un éxito.
        var used = await NewChallengeAsync(client);
        Assert.Equal(HttpStatusCode.OK, (await GoogleLoginAsync(client, subject, account.Email, challenge: used)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await GoogleLoginAsync(client, subject, account.Email, challenge: used)).StatusCode);

        // Vencido a los 5 minutos.
        var expired = await NewChallengeAsync(client);
        await ApiAdminDatabase.ExecuteAsync(
            "UPDATE auth_google_challenges SET created_at = created_at - INTERVAL '6 minutes', expires_at = expires_at - INTERVAL '6 minutes' WHERE challenge_hash = encode(sha256(convert_to(@c, 'UTF8')), 'hex')",
            ("c", expired.Id));
        Assert.Equal(HttpStatusCode.Unauthorized, (await GoogleLoginAsync(client, subject, account.Email, challenge: expired)).StatusCode);
    }

    [Fact]
    public async Task Login_ConcurrentAttemptsWithTheSameChallenge_OnlyOneSucceeds()
    {
        var account = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(account, subject);
        await using var host = Enabled();
        using var client = host.CreateClient();
        var challenge = await NewChallengeAsync(client);
        var token = factory.Google.Issue(subject, account.Email, challenge.Nonce);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ =>
            AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = challenge.Id, id_token = token })));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
        Assert.Equal(1, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_sessions WHERE account_id = @a", ("a", account.AccountId)));
    }

    [Fact]
    public async Task Login_DisabledOrUnverifiedLocalAccounts_AreDenied()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        foreach (var (verified, active) in new[] { (true, false), (false, true) })
        {
            var account = await factory.CreateAccountAsync(Sandbox, verified: verified, accountActive: active);
            var subject = NewSubject();
            await LinkDirectlyAsync(account, subject);

            var response = await GoogleLoginAsync(client, subject, account.Email);

            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_sessions WHERE account_id = @a", ("a", account.AccountId)));
        }
    }

    [Fact]
    public async Task Login_MissingSigningKey_FailsClosedWith503()
    {
        await using var host = Enabled(new() { ["Auth:Jwt:SigningKey"] = "" });
        using var client = host.CreateClient();

        var response = await GoogleLoginAsync(client, NewSubject(), "a@example.test");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    // ---------- Vinculación ----------

    private async Task<(TestAccount Account, string Bearer)> SessionAsync(HttpClient client, Guid? tenant = null, string? email = null)
    {
        var account = await factory.CreateAccountAsync(tenant ?? Sandbox, email: email);
        return (account, (await factory.LoginAsync(account, client)).AccessToken);
    }

    private Task<HttpResponseMessage> LinkAsync(HttpClient client, string bearer, Challenge challenge, string subject, string googleEmail, string? password, bool verified = true, string? nonce = null)
    {
        var token = factory.Google.Issue(subject, googleEmail, nonce ?? challenge.Nonce, verified);
        return AuthApi.PostAsync(client, "/api/auth/google/link", new { challenge_id = challenge.Id, id_token = token, password }, bearer);
    }

    [Fact]
    public async Task Link_WithPasswordAndValidGoogleToken_LinksAndEnablesGoogleLogin()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);
        var subject = NewSubject();
        var challenge = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);

        var link = await LinkAsync(client, bearer, challenge, subject, account.Email.ToUpperInvariant(), account.Password);

        Assert.Equal(HttpStatusCode.NoContent, link.StatusCode);
        Assert.Contains("no-store", link.Headers.CacheControl?.ToString());
        Assert.Equal(subject, await ApiAdminDatabase.ScalarAsync<string>("SELECT subject FROM auth_google_identities WHERE account_id = @a", ("a", account.AccountId)));
        Assert.Equal(HttpStatusCode.OK, (await GoogleLoginAsync(client, subject, account.Email)).StatusCode);
        // Máximo una identidad por cuenta.
        Assert.Equal(HttpStatusCode.Conflict, (await AuthApi.PostAsync(client, "/api/auth/google/link/challenge", bearer: bearer)).StatusCode);
        // El correo local no se modificó.
        Assert.Equal(account.Email, await ApiAdminDatabase.ScalarAsync<string>("SELECT email_normalized FROM auth_accounts WHERE id = @a", ("a", account.AccountId)));
    }

    [Fact]
    public async Task Link_WithoutAuthenticationOrWithApiKeyOnly_Returns401()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/google/link/challenge")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/google/link", new { challenge_id = "x", id_token = "y", password = "z" })).StatusCode);
        client.DefaultRequestHeaders.Add("X-Api-Key", CustomWebApplicationFactory.ApiKey);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/google/link/challenge")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/google/link", new { })).StatusCode);
    }

    [Fact]
    public async Task Link_WrongPassword_IsRejectedAndLinksNothing()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);
        var challenge = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);

        foreach (var password in new[] { "contraseña-incorrecta-larga", "", null })
        {
            var response = await LinkAsync(client, bearer, challenge, NewSubject(), account.Email, password);
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        }

        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE account_id = @a", ("a", account.AccountId)));
        // La contraseña incorrecta no consumió el desafío: el intento correcto posterior funciona.
        Assert.Equal(HttpStatusCode.NoContent, (await LinkAsync(client, bearer, challenge, NewSubject(), account.Email, account.Password)).StatusCode);
    }

    [Fact]
    public async Task Link_EmailMismatchOrUnverifiedGoogleEmailOrWrongNonce_IsRejected()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);

        var mismatch = await LinkAsync(client, bearer, await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer), NewSubject(), "otra-persona@example.test", account.Password);
        var unverified = await LinkAsync(client, bearer, await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer), NewSubject(), account.Email, account.Password, verified: false);
        var wrongNonce = await LinkAsync(client, bearer, await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer), NewSubject(), account.Email, account.Password, nonce: OpaqueNonce());

        Assert.All(new[] { mismatch, unverified, wrongNonce }, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE account_id = @a", ("a", account.AccountId)));
    }

    [Fact]
    public async Task Link_ChallengesAreBoundToAccountAndSessionAndPurpose()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (accountA, bearerA) = await SessionAsync(client);
        var (accountB, bearerB) = await SessionAsync(client);
        var secondA = (await factory.LoginAsync(accountA, client)).AccessToken;
        var challengeA = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearerA);

        // Otra cuenta con el desafío de A.
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, bearerB, challengeA, NewSubject(), accountB.Email, accountB.Password)).StatusCode);
        // La misma cuenta pero otra sesión.
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, secondA, challengeA, NewSubject(), accountA.Email, accountA.Password)).StatusCode);
        // Un desafío de inicio de sesión no sirve para vincular.
        var loginChallenge = await NewChallengeAsync(client);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, bearerA, loginChallenge, NewSubject(), accountA.Email, accountA.Password)).StatusCode);
        // Y uno de vinculación no sirve para iniciar sesión.
        Assert.Equal(HttpStatusCode.Unauthorized, (await GoogleLoginAsync(client, NewSubject(), accountA.Email, challenge: challengeA)).StatusCode);

        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>(
            "SELECT count(*) FROM auth_google_identities WHERE account_id IN (@a, @b)", ("a", accountA.AccountId), ("b", accountB.AccountId)));
        // El desafío original sigue siendo utilizable por su cuenta y sesión legítimas.
        Assert.Equal(HttpStatusCode.NoContent, (await LinkAsync(client, bearerA, challengeA, NewSubject(), accountA.Email, accountA.Password)).StatusCode);
    }

    [Fact]
    public async Task Link_ExpiredOrReusedChallenge_IsRejected()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);
        var expired = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);
        await ApiAdminDatabase.ExecuteAsync(
            "UPDATE auth_google_challenges SET created_at = created_at - INTERVAL '6 minutes', expires_at = expires_at - INTERVAL '6 minutes' WHERE challenge_hash = encode(sha256(convert_to(@c, 'UTF8')), 'hex')", ("c", expired.Id));

        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, bearer, expired, NewSubject(), account.Email, account.Password)).StatusCode);

        var fresh = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);
        Assert.Equal(HttpStatusCode.NoContent, (await LinkAsync(client, bearer, fresh, NewSubject(), account.Email, account.Password)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await LinkAsync(client, bearer, fresh, NewSubject(), account.Email, account.Password)).StatusCode);
    }

    [Fact]
    public async Task Link_SubjectAlreadyLinkedElsewhere_ConflictsWithoutExposingTheOtherAccount()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var owner = await factory.CreateAccountAsync(Sandbox);
        var subject = NewSubject();
        await LinkDirectlyAsync(owner, subject);
        var (account, bearer) = await SessionAsync(client);
        var challenge = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);

        var response = await LinkAsync(client, bearer, challenge, subject, account.Email, account.Password);

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(owner.Email, text);
        Assert.DoesNotContain(owner.AccountId.ToString(), text);
        Assert.DoesNotContain(subject, text);
    }

    [Fact]
    public async Task Link_ConcurrentAttemptsForTheSameSubject_LinkExactlyOneAccount()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var subject = NewSubject();
        var contenders = new List<(TestAccount Account, string Bearer, Challenge Challenge)>();
        for (var i = 0; i < 4; i++)
        {
            var (account, bearer) = await SessionAsync(client);
            contenders.Add((account, bearer, await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer)));
        }

        var responses = await Task.WhenAll(contenders.Select(c => LinkAsync(client, c.Bearer, c.Challenge, subject, c.Account.Email, c.Account.Password)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
        Assert.Equal(1, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE subject = @s", ("s", subject)));
    }

    [Fact]
    public async Task Link_AfterPasswordReset_IsRejectedBecauseTheSessionAndCredentialAreGone()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);
        var challenge = await NewChallengeAsync(client, "/api/auth/google/link/challenge", bearer);
        await AuthApi.PostAsync(client, "/api/auth/forgot-password", new { email = account.Email });
        var token = factory.Emails.Last(account.Email, Akryonix.BotIa.Core.Auth.AccountTokenPurpose.ResetPassword)!.Token;
        Assert.Equal(HttpStatusCode.OK, (await AuthApi.PostAsync(client, "/api/auth/reset-password", new { token, password = "contraseña-nueva-bien-larga-9" })).StatusCode);

        var response = await LinkAsync(client, bearer, challenge, NewSubject(), account.Email, account.Password);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_google_identities WHERE account_id = @a", ("a", account.AccountId)));
        // Con una sesión nueva, la contraseña anterior ya no sirve para reautenticar.
        var fresh = (await factory.LoginAsync(account with { Password = "contraseña-nueva-bien-larga-9" }, client)).AccessToken;
        var again = await NewChallengeAsync(client, "/api/auth/google/link/challenge", fresh);
        Assert.Equal(HttpStatusCode.Forbidden, (await LinkAsync(client, fresh, again, NewSubject(), account.Email, account.Password)).StatusCode);
    }

    [Fact]
    public async Task LinkChallenge_ForAccountWithoutEligibleSession_IsRefused()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var (account, bearer) = await SessionAsync(client);
        await AuthApi.PostAsync(client, "/api/auth/logout", bearer: bearer);

        Assert.Equal(HttpStatusCode.Unauthorized, (await AuthApi.PostAsync(client, "/api/auth/google/link/challenge", bearer: bearer)).StatusCode);
    }

    // ---------- Registro, límites y secretos ----------

    [Fact]
    public async Task GoogleEndpoints_AreRateLimitedAndLogNoSecrets()
    {
        var logs = new CapturingLoggerProvider();
        await using var host = factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Google:Enabled"] = "true",
                ["Auth:Google:ClientId"] = "cliente-de-prueba.apps.googleusercontent.com",
                ["Auth:RateLimits:Google"] = "3",
            }));
            builder.ConfigureLogging(logging =>
            {
                logging.SetMinimumLevel(LogLevel.Trace);
                logging.AddProvider(logs);
            });
        });
        using var client = host.CreateClient();
        var token = factory.Google.Issue(NewSubject(), "a@example.test", OpaqueNonce());

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 5; i++)
        {
            statuses.Add((await AuthApi.PostAsync(client, "/api/auth/google/login", new { challenge_id = OpaqueNonce(), id_token = token })).StatusCode);
        }

        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[3]);
        Assert.Equal(HttpStatusCode.TooManyRequests, statuses[4]);
        Assert.DoesNotContain(token, string.Join('\n', logs.Messages));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await AuthApi.PostAsync(client, "/api/auth/google/challenge")).StatusCode);
    }

    [Fact]
    public async Task Registration_RemainsDisabledAndGoogleNeverRegisters()
    {
        await using var host = Enabled();
        using var client = host.CreateClient();
        var email = $"registro-{Guid.NewGuid():N}@example.test";

        var response = await AuthApi.PostAsync(client, "/api/auth/register", new { email, password = CustomWebApplicationFactory.TestPassword, business_name = "X", full_name = "Y" });
        await GoogleLoginAsync(client, NewSubject(), email);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, await ApiAdminDatabase.ScalarAsync<long>("SELECT count(*) FROM auth_accounts WHERE email_normalized = @e", ("e", email)));
    }
}
