using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>
/// Tokens de verificación de correo y recuperación (migración 010). Consumo atómico de un solo uso; solo se
/// envían hashes. El restablecimiento revoca todas las sesiones de la cuenta en la misma transacción.
/// </summary>
public sealed class PostgresAccountTokenStore(NpgsqlDataSource dataSource) : IAccountTokenStore
{
    public async Task<bool> IssueAsync(
        Guid accountId,
        AccountTokenPurpose purpose,
        string tokenHash,
        DateTimeOffset now,
        DateTimeOffset expiresAt,
        TimeSpan minimumInterval,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand(
            "SELECT auth_issue_account_token(@account_id, @purpose, @token_hash, @now, @expires_at, @interval)");
        command.Parameters.Add(new NpgsqlParameter("account_id", NpgsqlDbType.Uuid) { Value = accountId });
        command.Parameters.Add(new NpgsqlParameter("purpose", NpgsqlDbType.Text) { Value = Storage(purpose) });
        command.Parameters.Add(new NpgsqlParameter("token_hash", NpgsqlDbType.Text) { Value = tokenHash });
        command.Parameters.Add(Timestamp("now", now));
        command.Parameters.Add(Timestamp("expires_at", expiresAt));
        command.Parameters.Add(new NpgsqlParameter("interval", NpgsqlDbType.Integer)
        {
            Value = (int)Math.Ceiling(minimumInterval.TotalSeconds),
        });
        return (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    public async Task<bool> VerifyEmailAsync(string tokenHash, DateTimeOffset now, CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT auth_verify_email(@token_hash, @now)");
        command.Parameters.Add(new NpgsqlParameter("token_hash", NpgsqlDbType.Text) { Value = tokenHash });
        command.Parameters.Add(Timestamp("now", now));
        return await command.ExecuteScalarAsync(cancellationToken) is Guid;
    }

    public async Task<bool> ResetPasswordAsync(
        string tokenHash,
        PasswordHash newPassword,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        await using var command = dataSource.CreateCommand("SELECT auth_reset_password(@token_hash, @password_hash, @now)");
        command.Parameters.Add(new NpgsqlParameter("token_hash", NpgsqlDbType.Text) { Value = tokenHash });
        command.Parameters.Add(new NpgsqlParameter("password_hash", NpgsqlDbType.Text) { Value = newPassword.Reveal() });
        command.Parameters.Add(Timestamp("now", now));
        return await command.ExecuteScalarAsync(cancellationToken) is Guid;
    }

    private static string Storage(AccountTokenPurpose purpose) => purpose switch
    {
        AccountTokenPurpose.VerifyEmail => "verify_email",
        AccountTokenPurpose.ResetPassword => "reset_password",
        _ => throw new AuthValidationException("El propósito del token no es válido."),
    };

    private static NpgsqlParameter Timestamp(string name, DateTimeOffset value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value.ToUniversalTime() };
}
