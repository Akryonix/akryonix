using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;

namespace Akryonix.BotIa.Infrastructure.BotConfigs;

/// <summary>
/// Implementación de <see cref="IBotConfigRepository"/> sobre PostgreSQL (tabla <c>bot_configs</c>).
/// Cada consulta corre en una transacción con el tenant fijado (RLS) y además filtra por
/// <c>tenant_id</c>, como doble barrera (AGENTS.md §6.1).
/// </summary>
public sealed class PostgresBotConfigRepository(NpgsqlDataSource dataSource) : IBotConfigRepository
{
    private const string SelectActiveByTenant = """
        SELECT id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
               enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        FROM bot_configs
        WHERE tenant_id = @tenant_id AND is_active
        ORDER BY created_at, id
        """;

    public async Task<IReadOnlyList<BotConfig>> GetActiveByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectActiveByTenant);
        command.Parameters.AddWithValue("tenant_id", tenantId);

        var bots = new List<BotConfig>();

        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                bots.Add(Map(reader));
            }
        }

        await scope.CommitAsync(cancellationToken);

        return bots;
    }

    private static BotConfig Map(NpgsqlDataReader reader) => new()
    {
        Id = reader.GetGuid(0),
        TenantId = reader.GetGuid(1),
        ChannelId = reader.IsDBNull(2) ? null : reader.GetGuid(2),
        Name = reader.GetString(3),
        SystemPrompt = reader.GetString(4),
        Tone = reader.GetString(5),
        LlmProvider = reader.GetString(6),
        LlmModel = reader.GetString(7),
        EnabledTools = BotConfigJsonMapper.ParseEnabledTools(reader.GetString(8)),
        BusinessHours = BotConfigJsonMapper.ParseBusinessHours(reader.GetString(9)),
        IsActive = reader.GetBoolean(10),
        CreatedAt = reader.GetFieldValue<DateTimeOffset>(11),
        UpdatedAt = reader.GetFieldValue<DateTimeOffset>(12),
    };
}
