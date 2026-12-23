using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.Messages;

/// <summary>
/// Implementación de <see cref="IMessageRepository"/> sobre PostgreSQL (tabla <c>messages</c>).
/// Los duplicados por <c>external_message_id</c> los descarta el índice único
/// <c>uq_messages_tenant_external_id</c>, sin error.
/// </summary>
public sealed class PostgresMessageRepository(NpgsqlDataSource dataSource) : IMessageRepository
{
    private const string Columns = """
        id, tenant_id, conversation_id, direction, sender_type, message_type, content, media_url,
        external_message_id, status, input_tokens, output_tokens, estimated_cost_micros, created_at
        """;

    private const string Insert = $"""
        INSERT INTO messages ({Columns})
        VALUES (@id, @tenant_id, @conversation_id, @direction, @sender_type, @message_type, @content, @media_url,
                @external_message_id, @status, @input_tokens, @output_tokens, @estimated_cost_micros, @created_at)
        ON CONFLICT (tenant_id, external_message_id) WHERE external_message_id IS NOT NULL DO NOTHING
        """;

    private const string MarkOutboundSent = """
        UPDATE messages
        SET status = 'sent',
            external_message_id = @external_message_id
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND direction = 'outbound'
          AND status = 'queued'
        """;

    private const string MarkOutboundFailed = """
        UPDATE messages
        SET status = 'failed'
        WHERE tenant_id = @tenant_id
          AND id = @id
          AND direction = 'outbound'
          AND status = 'queued'
        """;

    private const string Exists = """
        SELECT EXISTS (
            SELECT 1 FROM messages WHERE tenant_id = @tenant_id AND external_message_id = @external_message_id)
        """;

    private const string SelectByConversation = $"""
        SELECT {Columns}
        FROM messages
        WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
        ORDER BY created_at, id
        """;

    // Toma los últimos N (orden descendente) y los devuelve del más antiguo al más reciente.
    private const string SelectRecentByConversation = $"""
        SELECT {Columns}
        FROM (
            SELECT {Columns}
            FROM messages
            WHERE tenant_id = @tenant_id AND conversation_id = @conversation_id
            ORDER BY created_at DESC, id DESC
            LIMIT @limit
        ) AS recent
        ORDER BY created_at, id
        """;

    public async Task<bool> AddAsync(Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(message);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, message.TenantId, cancellationToken);
        var inserted = await AddAsync(scope, message, cancellationToken);
        await scope.CommitAsync(cancellationToken);

        return inserted;
    }

    /// <summary>
    /// Inserta el mensaje dentro de una transacción existente, sin confirmarla. Devuelve <c>false</c> si
    /// ya existía uno con el mismo id externo en el tenant.
    /// </summary>
    public static async Task<bool> AddAsync(TenantTransaction scope, Message message, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(message);

        await using var command = scope.CreateCommand(Insert);
        command.Parameters.AddWithValue("id", message.Id);
        command.Parameters.AddWithValue("tenant_id", message.TenantId);
        command.Parameters.AddWithValue("conversation_id", message.ConversationId);
        command.Parameters.AddWithValue("direction", MessageEnumMapper.ToDatabase(message.Direction));
        command.Parameters.AddWithValue("sender_type", MessageEnumMapper.ToDatabase(message.SenderType));
        command.Parameters.AddWithValue("message_type", MessageEnumMapper.ToDatabase(message.Type));
        AddNullableText(command, "content", message.Content);
        AddNullableText(command, "media_url", message.MediaUrl);
        AddNullableText(command, "external_message_id", message.ExternalMessageId);
        command.Parameters.AddWithValue("status", MessageEnumMapper.ToDatabase(message.Status));
        command.Parameters.AddWithValue("input_tokens", message.InputTokens);
        command.Parameters.AddWithValue("output_tokens", message.OutputTokens);
        command.Parameters.AddWithValue("estimated_cost_micros", message.EstimatedCostMicros);
        // Npgsql solo escribe DateTimeOffset en timestamptz con offset 0 (UTC).
        command.Parameters.AddWithValue("created_at", message.CreatedAt.ToUniversalTime());

        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>
    /// Marca un mensaje saliente en cola como aceptado por el canal dentro de una transacción existente,
    /// preservando contenido, remitente y metadatos de tokens.
    /// </summary>
    public static async Task<bool> MarkOutboundSentAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid messageId,
        string externalMessageId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentException.ThrowIfNullOrWhiteSpace(externalMessageId);

        await using var command = scope.CreateCommand(MarkOutboundSent);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", messageId);
        command.Parameters.AddWithValue("external_message_id", externalMessageId);

        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    /// <summary>
    /// Marca un mensaje saliente en cola como fallido definitivamente dentro de una transacción existente,
    /// preservando contenido, remitente y metadatos de tokens.
    /// </summary>
    public static async Task<bool> MarkOutboundFailedAsync(
        TenantTransaction scope,
        Guid tenantId,
        Guid messageId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);

        await using var command = scope.CreateCommand(MarkOutboundFailed);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", messageId);

        return await command.ExecuteNonQueryAsync(cancellationToken) == 1;
    }

    public async Task<bool> ExistsByExternalIdAsync(
        Guid tenantId,
        string externalMessageId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(externalMessageId);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(Exists);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("external_message_id", externalMessageId);

        var exists = (bool)(await command.ExecuteScalarAsync(cancellationToken))!;
        await scope.CommitAsync(cancellationToken);

        return exists;
    }

    public async Task<IReadOnlyList<Message>> ListRecentByConversationAsync(
        Guid tenantId,
        Guid conversationId,
        int limit,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectRecentByConversation);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("conversation_id", conversationId);
        command.Parameters.AddWithValue("limit", limit);

        var messages = new List<Message>();

        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                messages.Add(Map(reader));
            }
        }

        await scope.CommitAsync(cancellationToken);

        return messages;
    }

    public async Task<IReadOnlyList<Message>> ListByConversationAsync(
        Guid tenantId,
        Guid conversationId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectByConversation);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("conversation_id", conversationId);

        var messages = new List<Message>();

        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                messages.Add(Map(reader));
            }
        }

        await scope.CommitAsync(cancellationToken);

        return messages;
    }

    private static void AddNullableText(NpgsqlCommand command, string name, string? value) =>
        command.Parameters.Add(new NpgsqlParameter(name, NpgsqlDbType.Text) { Value = (object?)value ?? DBNull.Value });

    private static Message Map(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        TenantId = reader.GetGuid(1),
        ConversationId = reader.GetGuid(2),
        Direction = MessageEnumMapper.FromDatabase<MessageDirection>(reader.GetString(3)),
        SenderType = MessageEnumMapper.FromDatabase<MessageSenderType>(reader.GetString(4)),
        Type = MessageEnumMapper.FromDatabase<MessageType>(reader.GetString(5)),
        Content = reader.IsDBNull(6) ? null : reader.GetString(6),
        MediaUrl = reader.IsDBNull(7) ? null : reader.GetString(7),
        ExternalMessageId = reader.IsDBNull(8) ? null : reader.GetString(8),
        Status = MessageEnumMapper.FromDatabase<MessageStatus>(reader.GetString(9)),
        InputTokens = reader.GetInt32(10),
        OutputTokens = reader.GetInt32(11),
        EstimatedCostMicros = reader.GetInt64(12),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(13),
    };
}
