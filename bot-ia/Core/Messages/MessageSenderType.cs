namespace Akryonix.BotIa.Core.Messages;

/// <summary>Quién escribió el mensaje (CHECK <c>ck_messages_sender_type</c>).</summary>
public enum MessageSenderType
{
    /// <summary>"contact": el cliente.</summary>
    Contact,

    /// <summary>"bot": respuesta generada por la IA.</summary>
    Bot,

    /// <summary>"human": un asesor desde el panel.</summary>
    Human,

    /// <summary>"system": mensaje automático configurado, como el de fuera de horario.</summary>
    System
}
