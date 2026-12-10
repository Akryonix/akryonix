namespace Akryonix.BotIa.Core.Messages;

/// <summary>Tipo de contenido (CHECK <c>ck_messages_message_type</c>).</summary>
public enum MessageType
{
    Text,
    Image,
    Audio,
    Video,
    Document,
    Sticker,
    Location,
    Contacts,
    Interactive,
    Button,
    Reaction,
    Template,
    Unsupported
}
