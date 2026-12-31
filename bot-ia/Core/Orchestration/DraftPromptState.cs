namespace Akryonix.BotIa.Core.Orchestration;

/// <summary>Estado del borrador del cliente que se informa al modelo (dato del backend) para interpretar «confirmo».</summary>
public enum DraftPromptState
{
    /// <summary>Sin borrador pendiente de confirmación.</summary>
    None,

    /// <summary>Se presentó un resumen y el borrador espera la confirmación explícita del cliente.</summary>
    PendingConfirmation,
}
