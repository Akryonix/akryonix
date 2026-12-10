namespace Akryonix.BotIa.Core.Messages;

/// <summary>Sentido del mensaje (CHECK <c>ck_messages_direction</c>).</summary>
public enum MessageDirection
{
    /// <summary>"inbound": lo escribió el cliente.</summary>
    Inbound,

    /// <summary>"outbound": lo envió el negocio (bot, asesor o sistema).</summary>
    Outbound
}
