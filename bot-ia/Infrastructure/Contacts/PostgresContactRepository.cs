using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Contacts;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Contacts;

/// <summary>
/// Implementación de <see cref="IContactRepository"/> sobre PostgreSQL (tabla <c>contacts</c>).
/// Crear o reutilizar el contacto es una sola instrucción atómica (<c>INSERT ... ON CONFLICT</c>
/// sobre la restricción única <c>(tenant_id, channel_id, external_user_id)</c>), así dos mensajes
/// simultáneos del mismo cliente nunca crean dos contactos.
/// </summary>
public sealed class PostgresContactRepository(NpgsqlDataSource dataSource) : IContactRepository
{
    private const string Upsert = """
        INSERT INTO contacts (tenant_id, channel_id, external_user_id, full_name, phone)
        VALUES (@tenant_id, @channel_id, @external_user_id, @full_name, @phone)
        ON CONFLICT (tenant_id, channel_id, external_user_id) DO UPDATE
        SET full_name = COALESCE(EXCLUDED.full_name, contacts.full_name),
            phone = COALESCE(EXCLUDED.phone, contacts.phone)
        RETURNING id, tenant_id, channel_id, external_user_id, full_name, phone
        """;

    public async Task<Contact> GetOrCreateAsync(
        Guid tenantId,
        Guid channelId,
        string externalUserId,
        string? fullName,
        string? phone,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalUserId);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        var contact = await GetOrCreateAsync(
            scope, tenantId, channelId, externalUserId, fullName, phone, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return contact;
    }

    /// <summary>
    /// Crea o reutiliza el contacto dentro de una transacción existente, sin confirmarla. La fila queda
    /// bloqueada hasta el final de la transacción, lo que serializa el procesamiento del mismo contacto.
    /// </summary>
    public static async Task<Contact> GetOrCreateAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid channelId,
        string externalUserId,
        string? fullName,
        string? phone,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalUserId);

        await using var command = scope.CreateCommand(Upsert);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", channelId);
        command.Parameters.AddWithValue("external_user_id", externalUserId);
        command.Parameters.Add(new NpgsqlParameter("full_name", NpgsqlDbType.Varchar) { Value = (object?)fullName ?? DBNull.Value });
        command.Parameters.Add(new NpgsqlParameter("phone", NpgsqlDbType.Varchar) { Value = (object?)phone ?? DBNull.Value });

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        await reader.ReadAsync(cancellationToken);

        return new Contact
        {
            Id = reader.GetGuid(0),
            TenantId = reader.GetGuid(1),
            ChannelId = reader.GetGuid(2),
            ExternalUserId = reader.GetString(3),
            FullName = reader.IsDBNull(4) ? null : reader.GetString(4),
            Phone = reader.IsDBNull(5) ? null : reader.GetString(5),
        };
    }
}
