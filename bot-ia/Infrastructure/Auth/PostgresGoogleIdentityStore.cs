using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>
/// Identidades de Google y desafíos mediante funciones <c>SECURITY DEFINER</c> (migración 012). Cada operación es una
/// única llamada atómica que consume el desafío junto con su operación; solo viajan hashes de secretos.
/// </summary>
public sealed class PostgresGoogleIdentityStore(NpgsqlDataSource dataSource) : IGoogleIdentityStore
{
    public async Task CreateLoginChallengeAsync(
        string challengeHash,
        string nonceHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT auth_google_create_login_challenge(@challenge, @nonce, @now, @expires)");
        command.Parameters.Add(Text("challenge", challengeHash));
        command.Parameters.Add(Text("nonce", nonceHash));
        command.Parameters.Add(Timestamp("now", now));
        command.Parameters.Add(Timestamp("expires", expiresAt));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task<GoogleLinkChallengeStatus> CreateLinkChallengeAsync(
        Guid sessionId,
        Guid accountId,
        string challengeHash,
        string nonceHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT auth_google_create_link_challenge(@session, @account, @challenge, @nonce, @now, @expires)");
        command.Parameters.Add(new NpgsqlParameter("session", NpgsqlDbType.Uuid) { Value = sessionId });
        command.Parameters.Add(new NpgsqlParameter("account", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(Text("challenge", challengeHash));
        command.Parameters.Add(Text("nonce", nonceHash));
        command.Parameters.Add(Timestamp("now", now));
        command.Parameters.Add(Timestamp("expires", expiresAt));
        return (string)(await command.ExecuteScalarAsync(cancellationToken))! switch
        {
            "ok" => GoogleLinkChallengeStatus.Created,
            "linked" => GoogleLinkChallengeStatus.AlreadyLinked,
            _ => GoogleLinkChallengeStatus.SessionNotEligible,
        };
    }

    public async Task<SessionState?> LoginAsync(
        string challengeHash,
        string nonceHash,
        string subject,
        string refreshTokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            SELECT status, account_id, session_id, selected_tenant_id, selected_membership_id, selection_version
            FROM auth_google_login(@challenge, @nonce, @subject, @now, @refresh, @expires)
            """);
        command.Parameters.Add(Text("challenge", challengeHash));
        command.Parameters.Add(Text("nonce", nonceHash));
        command.Parameters.Add(Text("subject", subject));
        command.Parameters.Add(Timestamp("now", now));
        command.Parameters.Add(Text("refresh", refreshTokenHash));
        command.Parameters.Add(Timestamp("expires", expiresAt));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken) || reader.GetString(0) != "ok")
        {
            return null;
        }

        return new SessionState(
            reader.GetGuid(2),
            reader.GetGuid(1),
            reader.IsDBNull(3) ? null : reader.GetGuid(3),
            reader.IsDBNull(4) ? null : reader.GetGuid(4),
            reader.GetInt32(5));
    }

    public async Task<GoogleLinkStatus> LinkAsync(
        string challengeHash,
        string nonceHash,
        Guid sessionId,
        Guid accountId,
        long credentialVersion,
        string subject,
        string googleEmail,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT auth_google_link(@challenge, @nonce, @session, @account, @version, @subject, @email, @now)");
        command.Parameters.Add(Text("challenge", challengeHash));
        command.Parameters.Add(Text("nonce", nonceHash));
        command.Parameters.Add(new NpgsqlParameter("session", NpgsqlDbType.Uuid) { Value = sessionId });
        command.Parameters.Add(new NpgsqlParameter("account", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(new NpgsqlParameter("version", NpgsqlDbType.Bigint) { Value = credentialVersion });
        command.Parameters.Add(Text("subject", subject));
        command.Parameters.Add(Text("email", googleEmail));
        command.Parameters.Add(Timestamp("now", now));
        return (string)(await command.ExecuteScalarAsync(cancellationToken))! switch
        {
            "linked" => GoogleLinkStatus.Linked,
            "account" => GoogleLinkStatus.AccountNotEligible,
            "credential" => GoogleLinkStatus.CredentialChanged,
            "session" => GoogleLinkStatus.SessionNotValid,
            "challenge" => GoogleLinkStatus.ChallengeInvalid,
            "email" => GoogleLinkStatus.EmailMismatch,
            _ => GoogleLinkStatus.Conflict,
        };
    }

    private static NpgsqlParameter Text(string name, string value) => new(name, NpgsqlDbType.Text) { Value = value };

    private static NpgsqlParameter Timestamp(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() };
}
