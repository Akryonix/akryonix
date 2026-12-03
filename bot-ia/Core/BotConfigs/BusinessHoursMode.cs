namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Cómo afecta el horario al bot (campo <c>mode</c> de <c>business_hours</c>).
/// </summary>
public enum BusinessHoursMode
{
    /// <summary>
    /// "handoff_only": el bot responde siempre; fuera de horario solo no transfiere a un humano.
    /// </summary>
    HandoffOnly,

    /// <summary>
    /// "full": fuera de horario el bot solo envía el mensaje de fuera de horario.
    /// </summary>
    Full
}
