using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Akryonix.BotIa.Api.Auth;

/// <summary>
/// Hasher basado en <see cref="PasswordHasher{TUser}"/> de ASP.NET Core Identity (formato V3: PBKDF2-HMAC-SHA512,
/// sal aleatoria de 128 bits, comparación de tiempo constante). Solo acepta el formato V3: cualquier otro valor
/// falla cerrado. El número de operaciones simultáneas está acotado.
/// </summary>
public sealed class IdentityAccountPasswordHasher : IAccountPasswordHasher, IDisposable
{
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(3);
    private readonly PasswordHasher<Credential> hasher;
    private readonly SemaphoreSlim gate;
    private readonly Lazy<string> decoy;

    public IdentityAccountPasswordHasher(AuthSettings settings)
    {
        hasher = new PasswordHasher<Credential>(Options.Create(new PasswordHasherOptions
        {
            CompatibilityMode = PasswordHasherCompatibilityMode.IdentityV3,
            IterationCount = settings.PasswordIterations,
        }));
        gate = new SemaphoreSlim(settings.MaxConcurrentPasswordOperations);
        decoy = new Lazy<string>(() => hasher.HashPassword(Subject, Guid.NewGuid().ToString("N")));
    }

    private static Credential Subject { get; } = new();

    public async Task<PasswordHash> HashAsync(string password, CancellationToken cancellationToken)
    {
        PasswordPolicy.Validate(password);
        await EnterAsync(cancellationToken);
        try
        {
            return PasswordHash.FromOpaque(hasher.HashPassword(Subject, password));
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> VerifyAsync(PasswordHash? stored, string password, CancellationToken cancellationToken)
    {
        await EnterAsync(cancellationToken);
        try
        {
            var candidate = stored?.Reveal();
            if (candidate is null || !IsIdentityV3(candidate))
            {
                // Trabajo comparable al de una cuenta real; el resultado siempre es negativo.
                hasher.VerifyHashedPassword(Subject, decoy.Value, password);
                return false;
            }

            return hasher.VerifyHashedPassword(Subject, candidate, password)
                is PasswordVerificationResult.Success or PasswordVerificationResult.SuccessRehashNeeded;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private async Task EnterAsync(CancellationToken cancellationToken)
    {
        if (!await gate.WaitAsync(GateTimeout, cancellationToken))
        {
            throw new AuthBusyException();
        }
    }

    private static bool IsIdentityV3(string encoded)
    {
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            return bytes.Length > 13 && bytes[0] == 0x01;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private sealed class Credential;
}
