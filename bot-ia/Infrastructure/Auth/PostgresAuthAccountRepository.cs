using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>
/// Lectura de cuentas globales mediante funciones <c>SECURITY DEFINER</c> estrechas (migración 009). El rol de
/// aplicación no tiene acceso directo a <c>auth_accounts</c>. Son operaciones previas al tenant, por lo que no
/// usan <c>TenantTransaction</c>; cada una recibe solo parámetros tipados.
/// </summary>
public sealed class PostgresAuthAccountRepository(NpgsqlDataSource dataSource) : IAuthAccountRepository
{
    private const string FindByEmail = """
        SELECT account_id, email, password_hash, email_verified_at, status, credential_version
        FROM auth_get_login_account(@email)
        """;

    private const string FindSummary = """
        SELECT account_id, email, email_verified_at, status
        FROM auth_get_account_summary(@account_id)
        """;

    private const string ListMemberships = """
        SELECT membership_id, tenant_id, tenant_name, tenant_status, role, is_active
        FROM auth_list_account_memberships(@account_id)
        """;

    private const string Resolve = """
        SELECT account_id, account_status, email_verified, membership_id, tenant_id, tenant_status, role, membership_active
        FROM auth_resolve_membership(@account_id, @tenant_id)
        """;

    public async Task<AuthAccount?> FindByEmailAsync(EmailAddress email, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(email);

        await using var command = dataSource.CreateCommand(FindByEmail);
        command.Parameters.Add(new NpgsqlParameter("email", NpgsqlDbType.Text) { Value = email.Value });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return AuthAccount.Create(
            reader.GetGuid(0),
            EmailAddress.Parse(reader.GetString(1)),
            reader.IsDBNull(2) ? null : PasswordHash.FromOpaque(reader.GetString(2)),
            reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3),
            ParseAccountStatus(reader.GetString(4))) with { CredentialVersion = reader.GetInt64(5) };
    }

    public async Task<AuthAccount?> FindSummaryByIdAsync(Guid accountId, CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
        {
            throw new AuthValidationException("La cuenta es obligatoria.");
        }

        await using var command = dataSource.CreateCommand(FindSummary);
        command.Parameters.AddWithValue("account_id", accountId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return AuthAccount.Create(
            reader.GetGuid(0),
            EmailAddress.Parse(reader.GetString(1)),
            null,
            reader.IsDBNull(2) ? null : reader.GetFieldValue<DateTimeOffset>(2),
            ParseAccountStatus(reader.GetString(3)));
    }

    public async Task<IReadOnlyList<TenantMembership>> ListMembershipsAsync(
        Guid accountId,
        CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty)
        {
            throw new AuthValidationException("La cuenta es obligatoria.");
        }

        await using var command = dataSource.CreateCommand(ListMemberships);
        command.Parameters.AddWithValue("account_id", accountId);

        var memberships = new List<TenantMembership>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            memberships.Add(TenantMembership.Create(
                reader.GetGuid(0),
                reader.GetGuid(1),
                reader.GetString(2),
                IsTenantActive(reader.GetString(3)),
                MembershipRoles.FromStorage(reader.GetString(4)),
                reader.GetBoolean(5)));
        }

        return memberships;
    }

    public async Task<MembershipAuthorization?> ResolveMembershipAsync(
        Guid accountId,
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        if (accountId == Guid.Empty || tenantId == Guid.Empty)
        {
            throw new AuthValidationException("La cuenta y el negocio son obligatorios.");
        }

        await using var command = dataSource.CreateCommand(Resolve);
        command.Parameters.AddWithValue("account_id", accountId);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        if (!await reader.ReadAsync(cancellationToken))
        {
            return null;
        }

        return MembershipAuthorization.Create(
            reader.GetGuid(0),
            reader.GetGuid(4),
            reader.GetGuid(3),
            MembershipRoles.FromStorage(reader.GetString(6)),
            ParseAccountStatus(reader.GetString(1)),
            reader.GetBoolean(2),
            IsTenantActive(reader.GetString(5)),
            reader.GetBoolean(7));
    }

    private static AccountStatus ParseAccountStatus(string value) => value switch
    {
        "active" => AccountStatus.Active,
        "disabled" => AccountStatus.Disabled,
        _ => throw new AuthValidationException("El estado almacenado de la cuenta no es válido."),
    };

    // Cualquier estado distinto de 'active' deniega (falla cerrado).
    private static bool IsTenantActive(string status) => status == "active";
}
