using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>
/// Sesiones y refresh tokens rotativos mediante funciones <c>SECURITY DEFINER</c> (migraciones 010 y 011). Cada
/// operación es una única llamada atómica; solo viajan hashes de tokens.
/// </summary>
public sealed class PostgresAuthSessionStore(NpgsqlDataSource dataSource) : IAuthSessionStore
{
    public async Task<SessionState?> CreateAsync(
        Guid accountId,
        long credentialVersion,
        string refreshTokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        Guid? tenantId,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            SELECT session_id, selected_tenant_id, selected_membership_id, selection_version
            FROM auth_create_verified_session(@account_id, @credential_version, @refresh_hash, @now, @expires_at, @tenant_id)
            """);
        command.Parameters.Add(new NpgsqlParameter("account_id", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(new NpgsqlParameter("credential_version", NpgsqlDbType.Bigint) { Value = credentialVersion });
        command.Parameters.Add(new NpgsqlParameter("refresh_hash", NpgsqlDbType.Text) { Value = refreshTokenHash });
        command.Parameters.Add(Timestamp("now", now));
        command.Parameters.Add(Timestamp("expires_at", expiresAt));
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = (object?)tenantId ?? DBNull.Value });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return new SessionState(
            reader.GetGuid(0),
            accountId,
            reader.IsDBNull(1) ? null : reader.GetGuid(1),
            reader.IsDBNull(2) ? null : reader.GetGuid(2),
            reader.GetInt32(3));
    }

    public async Task<SessionState?> GetAsync(
        Guid sessionId,
        Guid accountId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            """
            SELECT session_id, account_id, selected_tenant_id, selected_membership_id, selection_version
            FROM auth_get_session(@session_id, @account_id, @now)
            """);
        command.Parameters.Add(new NpgsqlParameter("session_id", NpgsqlDbType.Uuid) { Value = sessionId });
        command.Parameters.Add(new NpgsqlParameter("account_id", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(Timestamp("now", now));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? ReadState(reader, 0) : null;
    }

    public async Task<RefreshRotation> RotateAsync(
        string currentHash,
        string newHash,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        // Una sola llamada: la función bloquea sesión y token y cambia el estado en la misma transacción.
        await using var command = dataSource.CreateCommand(
            """
            SELECT status, session_id, account_id, selected_tenant_id, selected_membership_id,
                   selection_version, expires_at
            FROM auth_rotate_refresh_token(@old_hash, @new_hash, @now)
            """);
        command.Parameters.Add(new NpgsqlParameter("old_hash", NpgsqlDbType.Text) { Value = currentHash });
        command.Parameters.Add(new NpgsqlParameter("new_hash", NpgsqlDbType.Text) { Value = newHash });
        command.Parameters.Add(Timestamp("now", now));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return new RefreshRotation(RefreshStatus.Invalid, null, null);
        }

        var status = reader.GetString(0) switch
        {
            "rotated" => RefreshStatus.Rotated,
            "replayed" => RefreshStatus.Replayed,
            "expired" => RefreshStatus.Expired,
            "denied" => RefreshStatus.Denied,
            _ => RefreshStatus.Invalid,
        };

        if (status != RefreshStatus.Rotated)
        {
            return new RefreshRotation(status, null, null);
        }

        return new RefreshRotation(
            status,
            new SessionState(
                reader.GetGuid(1),
                reader.GetGuid(2),
                reader.IsDBNull(3) ? null : reader.GetGuid(3),
                reader.IsDBNull(4) ? null : reader.GetGuid(4),
                reader.GetInt32(5)),
            reader.GetFieldValue<DateTimeOffset>(6));
    }

    public async Task<SessionState?> SelectTenantAsync(
        Guid sessionId,
        Guid accountId,
        Guid tenantId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT membership_id, selection_version FROM auth_select_tenant(@session_id, @account_id, @tenant_id, @now)");
        command.Parameters.Add(new NpgsqlParameter("session_id", NpgsqlDbType.Uuid) { Value = sessionId });
        command.Parameters.Add(new NpgsqlParameter("account_id", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(new NpgsqlParameter("tenant_id", NpgsqlDbType.Uuid) { Value = tenantId });
        command.Parameters.Add(Timestamp("now", now));

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken)
            ? new SessionState(sessionId, accountId, tenantId, reader.GetGuid(0), reader.GetInt32(1))
            : null;
    }

    public async Task<bool> RevokeAsync(
        Guid sessionId,
        Guid accountId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT auth_revoke_session(@session_id, @account_id, @now)");
        command.Parameters.Add(new NpgsqlParameter("session_id", NpgsqlDbType.Uuid) { Value = sessionId });
        command.Parameters.Add(new NpgsqlParameter("account_id", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(Timestamp("now", now));
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    private static SessionState ReadState(NpgsqlDataReader reader, int offset) =>
        new(
            reader.GetGuid(offset),
            reader.GetGuid(offset + 1),
            reader.IsDBNull(offset + 2) ? null : reader.GetGuid(offset + 2),
            reader.IsDBNull(offset + 3) ? null : reader.GetGuid(offset + 3),
            reader.GetInt32(offset + 4));

    private static NpgsqlParameter Timestamp(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() };
}
