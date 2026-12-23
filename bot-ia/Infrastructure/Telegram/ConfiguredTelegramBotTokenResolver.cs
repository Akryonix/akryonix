using Akryonix.BotIa.Core.Abstractions;

namespace Akryonix.BotIa.Infrastructure.Telegram;

/// <summary>
/// Resuelve el token del bot desde vínculos de configuración protegida (user-secrets o variables de
/// entorno). La coincidencia es exacta por tenant, canal y cuenta externa (comparación ordinal): no
/// existe token global ni búsqueda parcial.
/// <para>
/// El conjunto de vínculos se valida al construir y falla cerrado ante cualquier valor inválido,
/// duplicado o ambiguo (misma cuenta con dos tokens, o un mismo token compartido entre cuentas).
/// Los mensajes de error nunca incluyen tokens.
/// </para>
/// </summary>
public sealed class ConfiguredTelegramBotTokenResolver : ITelegramBotTokenResolver
{
    private readonly Dictionary<(Guid TenantId, Guid ChannelId), (string AccountId, string Token)> bindings = new();

    public ConfiguredTelegramBotTokenResolver(IEnumerable<TelegramBotBinding> bindings)
    {
        ArgumentNullException.ThrowIfNull(bindings);

        var tokens = new HashSet<string>(StringComparer.Ordinal);
        var count = 0;
        foreach (var binding in bindings)
        {
            count++;
            if (binding is null || !binding.IsValid)
            {
                throw new ArgumentException($"El vínculo de credenciales #{count} no es válido.", nameof(bindings));
            }

            if (!this.bindings.TryAdd((binding.TenantId, binding.ChannelId), (binding.ExternalAccountId, binding.BotToken)))
            {
                throw new ArgumentException(
                    $"El vínculo de credenciales #{count} duplica un tenant y canal ya configurados.",
                    nameof(bindings));
            }

            if (!tokens.Add(binding.BotToken))
            {
                throw new ArgumentException(
                    $"El vínculo de credenciales #{count} reutiliza el token de otra cuenta.",
                    nameof(bindings));
            }
        }

        if (count == 0)
        {
            throw new ArgumentException("Se requiere al menos un vínculo de credenciales.", nameof(bindings));
        }
    }

    public Task<string?> ResolveBotTokenAsync(TelegramChannelAccount account, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(account);
        cancellationToken.ThrowIfCancellationRequested();

        var token =
            bindings.TryGetValue((account.TenantId, account.ChannelId), out var binding) &&
            string.Equals(binding.AccountId, account.ExternalAccountId, StringComparison.Ordinal)
                ? binding.Token
                : null;
        return Task.FromResult(token);
    }
}
