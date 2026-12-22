using System.Text.Json;

namespace Akryonix.BotIa.Core.Jobs;

/// <summary>Validación compartida del payload JSON de los jobs.</summary>
internal static class JobPayload
{
    /// <summary>Exige un objeto JSON válido, igual que los atributos de productos.</summary>
    public static void Validate(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw new JobValidationException("El payload del job es obligatorio.");
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new JobValidationException("El payload del job debe ser un objeto JSON.");
            }
        }
        catch (JsonException exception)
        {
            throw new JobValidationException($"El payload del job no es JSON válido: {exception.Message}");
        }
    }
}
