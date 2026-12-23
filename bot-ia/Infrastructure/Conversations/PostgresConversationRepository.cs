using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Conversations;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Conversations;

/// <summary>
/// Implementación de <see cref="IConversationRepository"/> sobre PostgreSQL (tabla <c>conversations</c>).
/// Cada operación corre en una transacción con el tenant fijado (RLS) y filtra por <c>tenant_id</c>.
/// La base garantiza una sola conversación abierta por contacto y canal
/// (índice <c>uq_conversations_open_contact</c>).
/// </summary>
public sealed class PostgresConversationRepository(NpgsqlDataSource dataSource) : IConversationRepository
{
    private const string Columns = """
        id, tenant_id, channel_id, contact_id, bot_config_id, assigned_user_id,
        status, is_test, last_inbound_at, last_message_at
        """;

    // La conversación abierta (si la hay) va primero; si no, la más reciente.
    private const string SelectLatest = $"""
        SELECT {Columns}
        FROM conversations
        WHERE tenant_id = @tenant_id AND channel_id = @channel_id AND contact_id = @contact_id
        ORDER BY (status <> 'closed') DESC, created_at DESC, id DESC
        LIMIT 1
        FOR UPDATE
        """;

    private const string SelectById = $"""
        SELECT {Columns}
        FROM conversations
        WHERE tenant_id = @tenant_id AND id = @id
        """;

    private const string SelectByIdForUpdate = $"""
        SELECT {Columns}
        FROM conversations
        WHERE tenant_id = @tenant_id AND id = @id
        FOR UPDATE
        """;

    private const string Insert = $"""
        INSERT INTO conversations ({Columns})
        VALUES (@id, @tenant_id, @channel_id, @contact_id, @bot_config_id, @assigned_user_id,
                @status, @is_test, @last_inbound_at, @last_message_at)
        """;

    private const string Update = """
        UPDATE conversations
        SET bot_config_id = @bot_config_id,
            assigned_user_id = @assigned_user_id,
            status = @status,
            last_inbound_at = @last_inbound_at,
            last_message_at = @last_message_at
        WHERE tenant_id = @tenant_id AND id = @id
        """;

    private const string UpdateOutboundActivity = """
        UPDATE conversations
        SET last_message_at = GREATEST(COALESCE(last_message_at, @sent_at), @sent_at)
        WHERE tenant_id = @tenant_id AND id = @id
        """;

    public async Task<Conversation?> GetLatestAsync(
        Guid tenantId,
        Guid channelId,
        Guid contactId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        var conversation = await GetLatestAsync(scope, tenantId, channelId, contactId, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return conversation;
    }

    public async Task AddAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, conversation.TenantId, cancellationToken);
        await AddAsync(scope, conversation, cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }

    public async Task UpdateAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, conversation.TenantId, cancellationToken);
        await UpdateAsync(scope, conversation, cancellationToken);
        await scope.CommitAsync(cancellationToken);
    }

    /// <summary>Lee la conversación más reciente del contacto dentro de una transacción existente.</summary>
    public static async Task<Conversation?> GetLatestAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid channelId,
        Guid contactId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        await using var command = scope.CreateCommand(SelectLatest);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("channel_id", channelId);
        command.Parameters.AddWithValue("contact_id", contactId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        return await reader.ReadAsync(cancellationToken) ? Map(reader) : null;
    }

    /// <summary>
    /// Lee una conversación por id bloqueando su fila hasta el final de la transacción
    /// (<c>FOR UPDATE</c>), para revalidar su estado antes de persistir una respuesta.
    /// </summary>
    public static async Task<Conversation?> GetByIdForUpdateAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        await using var command = scope.CreateCommand(SelectByIdForUpdate);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", conversationId);

        await using var reader = await command.ExecuteReaderAsync(cancellationToken);

        return await reader.ReadAsync(cancellationToken) ? Map(reader) : null;
    }

    /// <summary>Lee una conversación por id sin bloquearla, en una transacción propia de solo lectura.</summary>
    public async Task<Conversation?> GetByIdAsync(
        Guid tenantId,
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectById);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", conversationId);

        Conversation? conversation = null;
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            if (await reader.ReadAsync(cancellationToken))
            {
                conversation = Map(reader);
            }
        }

        await scope.CommitAsync(cancellationToken);

        return conversation;
    }

    /// <summary>Inserta la conversación dentro de una transacción existente, sin confirmarla.</summary>
    public static async Task AddAsync(
        TenantTransaction scope,
        Conversation conversation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(conversation);

        await using var command = scope.CreateCommand(Insert);
        AddParameters(command, conversation);
        command.Parameters.AddWithValue("channel_id", conversation.ChannelId);
        command.Parameters.AddWithValue("contact_id", conversation.ContactId);
        command.Parameters.AddWithValue("is_test", conversation.IsTest);

        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>Actualiza la conversación dentro de una transacción existente, sin confirmarla.</summary>
    public static async Task UpdateAsync(
        TenantTransaction scope,
        Conversation conversation,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(conversation);

        await using var command = scope.CreateCommand(Update);
        AddParameters(command, conversation);

        if (await command.ExecuteNonQueryAsync(cancellationToken) == 0)
        {
            throw new InvalidOperationException(
                $"No existe la conversación {conversation.Id} del tenant {conversation.TenantId}.");
        }
    }

    /// <summary>
    /// Avanza <c>last_message_at</c> de forma monotónica sin alterar el estado ni el asesor asignado
    /// de la conversación.
    /// </summary>
    public static async Task RecordOutboundActivityAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid conversationId,
        DateTimeOffset sentAt,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        await using var command = scope.CreateCommand(UpdateOutboundActivity);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", conversationId);
        command.Parameters.Add(new NpgsqlParameter("sent_at", NpgsqlDbType.TimestampTz)
        {
            Value = sentAt.ToUniversalTime(),
        });

        if (await command.ExecuteNonQueryAsync(cancellationToken) != 1)
        {
            throw new InvalidOperationException(
                $"No existe la conversación {conversationId} del tenant {tenantId}.");
        }
    }

    /// <summary>Parámetros comunes al INSERT y al UPDATE.</summary>
    private static void AddParameters(NpgsqlCommand command, Conversation conversation)
    {
        command.Parameters.AddWithValue("id", conversation.Id);
        command.Parameters.AddWithValue("tenant_id", conversation.TenantId);
        command.Parameters.AddWithValue("status", ConversationStatusMapper.ToDatabase(conversation.Status));
        AddNullable(command, "bot_config_id", NpgsqlDbType.Uuid, conversation.BotConfigId);
        AddNullable(command, "assigned_user_id", NpgsqlDbType.Uuid, conversation.AssignedUserId);
        // Npgsql solo escribe DateTimeOffset en timestamptz con offset 0 (UTC).
        AddNullable(command, "last_inbound_at", NpgsqlDbType.TimestampTz, conversation.LastInboundAt?.ToUniversalTime());
        AddNullable(command, "last_message_at", NpgsqlDbType.TimestampTz, conversation.LastMessageAt?.ToUniversalTime());
    }

    private static void AddNullable<T>(NpgsqlCommand command, string name, NpgsqlDbType type, T? value)
        where T : struct =>
        command.Parameters.Add(new NpgsqlParameter(name, type) { Value = value.HasValue ? (object)value.Value : DBNull.Value });

    private static Conversation Map(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        TenantId = reader.GetGuid(1),
        ChannelId = reader.GetGuid(2),
        ContactId = reader.GetGuid(3),
        BotConfigId = reader.IsDBNull(4) ? null : reader.GetGuid(4),
        AssignedUserId = reader.IsDBNull(5) ? null : reader.GetGuid(5),
        Status = ConversationStatusMapper.FromDatabase(reader.GetString(6)),
        IsTest = reader.GetBoolean(7),
        LastInboundAt = reader.IsDBNull(8) ? null : reader.GetFieldValue<DateTimeOffset>(8),
        LastMessageAt = reader.IsDBNull(9) ? null : reader.GetFieldValue<DateTimeOffset>(9),
    };
}
