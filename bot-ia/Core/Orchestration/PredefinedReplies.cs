namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Respuestas predefinidas del sistema que no dependen de la IA.</summary>
public static class PredefinedReplies
{
    /// <summary>Aviso del piloto independiente del texto editable del negocio.</summary>
    public const string OutsideBusinessHours = "Estamos fuera del horario de atención. Escríbenos más tarde.";

    /// <summary>Mensaje enviado cuando ningún modelo pudo generar una respuesta.</summary>
    public const string LlmFailure =
        "Lo sentimos, en este momento tenemos una dificultad técnica. Por favor, inténtalo nuevamente en unos minutos.";
}
