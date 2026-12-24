namespace Akryonix.BotIa.Core.Auth;

/// <summary>Motivo de conflicto al aprovisionar una cuenta y su negocio.</summary>
public enum AuthConflictReason
{
    /// <summary>Ya existe una cuenta con ese correo normalizado; no se vincula implícitamente a otro negocio.</summary>
    EmailAlreadyRegistered,

    /// <summary>Ya existe un negocio con ese identificador (slug).</summary>
    BusinessSlugAlreadyExists,

    /// <summary>El plan indicado no existe o no está activo.</summary>
    PlanNotAvailable,
}

/// <summary>Conflicto de unicidad o de referencia en el aprovisionamiento. No incluye datos del solicitante.</summary>
public sealed class AuthConflictException(AuthConflictReason reason, Exception? innerException = null)
    : Exception($"Conflicto de aprovisionamiento: {reason}.", innerException)
{
    public AuthConflictReason Reason { get; } = reason;
}
