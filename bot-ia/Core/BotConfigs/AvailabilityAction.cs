namespace Akryonix.BotIa.Core.BotConfigs;

/// <summary>
/// Qué debe hacer el bot según su horario en un momento dado.
/// </summary>
public enum AvailabilityAction
{
    /// <summary>Dentro de horario (o sin horario): el bot responde y puede transferir a un humano.</summary>
    RespondNormally,

    /// <summary>Fuera de horario en modo "handoff_only": el bot responde, pero no transfiere a un humano.</summary>
    RespondWithoutHandoff,

    /// <summary>Fuera de horario en modo "full": solo se envía el mensaje de fuera de horario.</summary>
    SendOutOfHoursMessage
}
