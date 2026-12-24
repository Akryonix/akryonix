using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Auth;

/// <summary>
/// Aprovisiona cuenta, negocio, membresía <c>owner</c> y suscripción con una sola llamada a
/// <c>auth_provision_business_owner</c>: cualquier fallo revierte todo, de modo que no quedan cuentas ni
/// negocios huérfanos, incluso con registros concurrentes del mismo correo.
/// </summary>
public sealed class PostgresBusinessProvisioner(NpgsqlDataSource dataSource) : IBusinessProvisioner
{
    private const string UniqueViolation = "23505";
    private const string ForeignKeyViolation = "23503";
    private const string EmailConstraint = "uq_auth_accounts_email_normalized";
    private const string SlugConstraint = "tenants_slug_key";

    private const string Provision = """
        SELECT account_id, tenant_id, membership_id
        FROM auth_provision_business_owner(
            @email, @password_hash, @email_verified_at, @full_name, @phone, @country,
            @business_name, @business_slug, @plan_id, @subscription_status, @trial_ends_at,
            @period_start, @period_end)
        """;

    public async Task<ProvisionedBusiness> ProvisionAsync(
        BusinessProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            await using var connection = await dataSource.OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(cancellationToken);
            await using var command = new NpgsqlCommand(Provision, connection, transaction);

            command.Parameters.Add(Text("email", request.Email.Value));
            command.Parameters.Add(Text("password_hash", request.PasswordHash?.Reveal()));
            command.Parameters.Add(Timestamp("email_verified_at", request.EmailVerifiedAt));
            command.Parameters.Add(Text("full_name", request.FullName));
            command.Parameters.Add(Text("phone", request.Phone));
            command.Parameters.Add(Text("country", request.Country));
            command.Parameters.Add(Text("business_name", request.BusinessName));
            command.Parameters.Add(Text("business_slug", request.BusinessSlug));
            command.Parameters.Add(new NpgsqlParameter("plan_id", NpgsqlDbType.Uuid) { Value = request.PlanId });
            command.Parameters.Add(Text("subscription_status", request.SubscriptionStatus switch
            {
                ProvisionedSubscriptionStatus.Trialing => "trialing",
                ProvisionedSubscriptionStatus.Active => "active",
                _ => throw new AuthValidationException("El estado de la suscripción no es válido."),
            }));
            command.Parameters.Add(Timestamp("trial_ends_at", request.TrialEndsAt));
            command.Parameters.Add(Timestamp("period_start", request.PeriodStart));
            command.Parameters.Add(Timestamp("period_end", request.PeriodEnd));

            ProvisionedBusiness result;
            await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
            {
                if (!await reader.ReadAsync(cancellationToken))
                {
                    throw new InvalidOperationException("La base no devolvió el resultado del aprovisionamiento.");
                }

                result = new ProvisionedBusiness(reader.GetGuid(0), reader.GetGuid(1), reader.GetGuid(2));
            }

            await transaction.CommitAsync(cancellationToken);
            return result;
        }
        catch (PostgresException exception) when (exception.SqlState == UniqueViolation &&
                                                  exception.ConstraintName == EmailConstraint)
        {
            throw new AuthConflictException(AuthConflictReason.EmailAlreadyRegistered);
        }
        catch (PostgresException exception) when (exception.SqlState == UniqueViolation &&
                                                  exception.ConstraintName == SlugConstraint)
        {
            throw new AuthConflictException(AuthConflictReason.BusinessSlugAlreadyExists);
        }
        catch (PostgresException exception) when (exception.SqlState == ForeignKeyViolation)
        {
            throw new AuthConflictException(AuthConflictReason.PlanNotAvailable);
        }
    }

    private static NpgsqlParameter Text(string name, string? value) =>
        new(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value };

    private static NpgsqlParameter Timestamp(string name, DateTimeOffset? value) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = value is { } at ? at.ToUniversalTime() : DBNull.Value };
}
