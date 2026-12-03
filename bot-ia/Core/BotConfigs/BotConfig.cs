namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Configuración de un bot (tabla <c>bot_configs</c>).
/// <para>
/// Pendiente: <c>handoff_rules</c> se agregará cuando se defina su estructura.
/// </para>
/// </summary>
public sealed class BotConfig
{
    public const string DefaultName = "Default Bot";
    public const string DefaultTone = "friendly";
    public const string DefaultLlmProvider = "gemini";
    public const string DefaultLlmModel = "gemini-2.5-flash";

    public required Guid Id { get; init; }

    public required Guid TenantId { get; init; }

    /// <summary>Canal al que pertenece el bot. <c>null</c> = bot por defecto del tenant.</summary>
    public Guid? ChannelId { get; init; }

    public string Name { get; init; } = DefaultName;

    public required string SystemPrompt { get; init; }

    public string Tone { get; init; } = DefaultTone;

    public string LlmProvider { get; init; } = DefaultLlmProvider;

    public string LlmModel { get; init; } = DefaultLlmModel;

    public EnabledTools EnabledTools { get; init; } = EnabledTools.All;

    public BusinessHours BusinessHours { get; init; } = BusinessHours.AlwaysOpen;

    public bool IsActive { get; init; } = true;

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public bool IsTenantDefault => ChannelId is null;
}
