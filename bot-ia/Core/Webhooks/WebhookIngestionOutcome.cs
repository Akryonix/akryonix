namespace Akryonix.BotIa.Core.Webhooks;

/// <summary>Resultado de registrar un webhook recibido.</summary>
public enum WebhookIngestionOutcome
{
    /// <summary>Evento nuevo guardado y job encolado, ambos confirmados.</summary>
    Accepted,

    /// <summary>El evento ya estaba guardado; no se creó otro job.</summary>
    Duplicate,

    /// <summary>No existe un canal para la cuenta externa.</summary>
    ChannelNotFound,

    /// <summary>El canal existe pero está inactivo.</summary>
    ChannelInactive,
}
