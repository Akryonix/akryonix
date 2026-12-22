using Akryonix.BotIa.Core.BotConfigs;
using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>
/// Decide si un mensaje entrante recibe respuesta automática, componiendo las reglas existentes:
/// bot activo, conversación atendida por humano y horario del negocio.
/// <para>
/// No aplica la ventana de 24 horas de WhatsApp: no rige para Telegram (regla aprobada).
/// El llamador usa este planificador solo para canales sin esa ventana.
/// </para>
/// </summary>
public static class InboundReplyPlanner
{
    public static InboundReplyDecision Decide(BotConfig? bot, Conversation conversation, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(conversation);

        if (bot is null)
        {
            return new InboundReplyDecision(InboundReplyAction.NoActiveBot);
        }

        if (!conversation.BotCanRespond)
        {
            return new InboundReplyDecision(InboundReplyAction.NoReply);
        }

        var action = bot.BusinessHours.GetActionAt(now);

        return action == AvailabilityAction.SendOutOfHoursMessage
            ? new InboundReplyDecision(
                InboundReplyAction.SendOutOfHoursMessage,
                bot.BusinessHours.OutOfHoursMessage)
            : new InboundReplyDecision(
                InboundReplyAction.GenerateReply,
                HandoffAllowed: action == AvailabilityAction.RespondNormally);
    }
}
