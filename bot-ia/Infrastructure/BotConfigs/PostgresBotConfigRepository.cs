using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Infrastructure.Persistence;
using Npgsql;
using NpgsqlTypes;

namespace Akryonix.BotIa.Infrastructure.BotConfigs;

/// <summary>
/// Implementación de <see cref="IBotConfigRepository"/> sobre PostgreSQL (tabla <c>bot_configs</c>).
/// Cada consulta corre en una transacción con el tenant fijado (RLS) y además filtra por
/// <c>tenant_id</c>, como doble barrera (AGENTS.md §6.1).
/// </summary>
public sealed class PostgresBotConfigRepository(NpgsqlDataSource dataSource) :
    IBotConfigRepository,
    IBotConfigAdminRepository
{
    private const string SelectAll = """
        SELECT id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
               enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        FROM bot_configs
        WHERE tenant_id = @tenant_id
        ORDER BY created_at, id
        """;

    private const string SelectActiveByTenant = """
        SELECT id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
               enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        FROM bot_configs
        WHERE tenant_id = @tenant_id AND is_active
        ORDER BY created_at, id
        """;

    private const string SelectById = """
        SELECT id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
               enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        FROM bot_configs
        WHERE tenant_id = @tenant_id AND id = @id
        """;

    private const string Insert = """
        INSERT INTO bot_configs (
            id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
            enabled_tools, handoff_rules, business_hours, is_active)
        VALUES (
            @id, @tenant_id, @channel_id, @name, @system_prompt, @tone, @llm_provider, @llm_model,
            @enabled_tools, '{}'::jsonb, @business_hours, @is_active)
        RETURNING id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
                  enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        """;

    private const string Update = """
        UPDATE bot_configs
        SET channel_id = @channel_id,
            name = @name,
            system_prompt = @system_prompt,
            tone = @tone,
            llm_provider = @llm_provider,
            llm_model = @llm_model,
            enabled_tools = @enabled_tools,
            business_hours = @business_hours,
            is_active = @is_active
        WHERE tenant_id = @tenant_id AND id = @id
        RETURNING id, tenant_id, channel_id, name, system_prompt, tone, llm_provider, llm_model,
                  enabled_tools::text, business_hours::text, is_active, created_at, updated_at
        """;

    public async Task<IReadOnlyList<BotConfig>> GetActiveByTenantAsync(
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await QueryManyAsync(tenantId, SelectActiveByTenant, cancellationToken);

    public async Task<IReadOnlyList<BotConfig>> GetAllAsync(
        Guid tenantId,
        CancellationToken cancellationToken) =>
        await QueryManyAsync(tenantId, SelectAll, cancellationToken);

    public async Task<BotConfig?> GetByIdAsync(
        Guid tenantId,
        Guid botId,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(SelectById);
        command.Parameters.AddWithValue("tenant_id", tenantId);
        command.Parameters.AddWithValue("id", botId);

        var bot = await ReadSingleAsync(command, cancellationToken);
        await scope.CommitAsync(cancellationToken);
        return bot;
    }

    public Task<BotConfig> CreateAsync(BotConfig bot, CancellationToken cancellationToken) =>
        WriteAsync(bot, Insert, cancellationToken);

    public async Task<BotConfig?> UpdateAsync(BotConfig bot, CancellationToken cancellationToken)
    {
        try
        {
            return await WriteAsync(bot, Update, cancellationToken);
        }
        catch (BotNotFoundException)
        {
            return null;
        }
    }

    private async Task<IReadOnlyList<BotConfig>> QueryManyAsync(
        Guid tenantId,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, tenantId, cancellationToken);
        await using var command = scope.CreateCommand(sql);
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

    private async Task<BotConfig> WriteAsync(
        BotConfig bot,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var scope = await TenantTransaction.BeginAsync(dataSource, bot.TenantId, cancellationToken);
        await using var command = scope.CreateCommand(sql);
        AddParameters(command, bot);

        try
        {
            var saved = await ReadSingleAsync(command, cancellationToken);
            if (saved is null)
            {
                throw new BotNotFoundException();
            }

            await scope.CommitAsync(cancellationToken);
            return saved;
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            throw new BotConfigConflictException(ConflictMessage(exception.ConstraintName));
        }
        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            throw new BotConfigValidationException("El canal indicado no pertenece al tenant.");
        }
    }

    private static async Task<BotConfig?> ReadSingleAsync(
        NpgsqlCommand command,
        CancellationToken cancellationToken)
    {
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        return await reader.ReadAsync(cancellationToken) ? Map(reader) : null;
    }

    private static void AddParameters(NpgsqlCommand command, BotConfig bot)
    {
        command.Parameters.AddWithValue("id", bot.Id);
        command.Parameters.AddWithValue("tenant_id", bot.TenantId);
        command.Parameters.AddWithValue("channel_id", NpgsqlDbType.Uuid, (object?)bot.ChannelId ?? DBNull.Value);
        command.Parameters.AddWithValue("name", bot.Name);
        command.Parameters.AddWithValue("system_prompt", bot.SystemPrompt);
        command.Parameters.AddWithValue("tone", bot.Tone);
        command.Parameters.AddWithValue("llm_provider", bot.LlmProvider);
        command.Parameters.AddWithValue("llm_model", bot.LlmModel);
        command.Parameters.AddWithValue(
            "enabled_tools", NpgsqlDbType.Jsonb, BotConfigJsonMapper.SerializeEnabledTools(bot.EnabledTools));
        command.Parameters.AddWithValue(
            "business_hours", NpgsqlDbType.Jsonb, BotConfigJsonMapper.SerializeBusinessHours(bot.BusinessHours));
        command.Parameters.AddWithValue("is_active", bot.IsActive);
    }

    private static string ConflictMessage(string? constraintName) => constraintName switch
    {
        "uq_bot_configs_channel_active" => "Ya existe un bot activo para ese canal.",
        "uq_bot_configs_tenant_default" => "Ya existe un bot por defecto activo para el tenant.",
        _ => "La configuracion del bot entra en conflicto con otra existente.",
    };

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

    private sealed class BotNotFoundException : Exception;
}
