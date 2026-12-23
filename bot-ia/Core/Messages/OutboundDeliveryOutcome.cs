namespace Akryonix.BotIa.Core.Messages;

/// <summary>Clasificación del resultado devuelto por el transporte de entrega de Telegram.</summary>
public enum OutboundDeliveryOutcome
{
    /// <summary>El proveedor confirmó aceptación e informó su identificador de mensaje.</summary>
    Sent,

    /// <summary>El proveedor rechazó explícitamente el envío y permite reintentar.</summary>
    RetryableFailure,

    /// <summary>El proveedor rechazó definitivamente el envío o las credenciales no son válidas.</summary>
    PermanentFailure,

    /// <summary>No puede determinarse si el proveedor aceptó o no el mensaje.</summary>
    Uncertain,
}
