namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Herramientas que el bot tiene habilitadas (columna <c>bot_configs.enabled_tools</c>).
/// </summary>
public sealed record EnabledTools(bool Catalog, bool Leads, bool Faq, bool Handoff)
{
    public const string CatalogKey = "catalog";
    public const string LeadsKey = "leads";
    public const string FaqKey = "faq";
    public const string HandoffKey = "handoff";

    /// <summary>Valor por defecto de la base: todas las herramientas habilitadas.</summary>
    public static EnabledTools All { get; } = new(true, true, true, true);

    /// <summary>
    /// Crea la configuración a partir de las claves del JSON.
    /// Una clave ausente se considera deshabilitada (<c>false</c>).
    /// </summary>
    public static EnabledTools FromFlags(IReadOnlyDictionary<string, bool> flags)
    {
        ArgumentNullException.ThrowIfNull(flags);

        return new EnabledTools(
            Catalog: flags.GetValueOrDefault(CatalogKey),
            Leads: flags.GetValueOrDefault(LeadsKey),
            Faq: flags.GetValueOrDefault(FaqKey),
            Handoff: flags.GetValueOrDefault(HandoffKey));
    }
}
