using System.Collections.Concurrent;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Tests.Fakes;

/// <summary>Doble determinista del validador de Google: sin red ni criptografía; los tokens "emitidos" son opacos.</summary>
public sealed class FakeGoogleIdTokenValidator : IGoogleIdTokenValidator
{
    private readonly ConcurrentDictionary<string, GoogleIdentityClaims> tokens = new();

    /// <summary>Emite un token de prueba con los claims indicados.</summary>
    public string Issue(string subject, string email, string nonce, bool emailVerified = true)
    {
        var token = $"fake-google-token-{Guid.NewGuid():N}";
        tokens[token] = new GoogleIdentityClaims(subject, EmailAddress.Parse(email), emailVerified, nonce);
        return token;
    }

    public Task<GoogleIdentityClaims?> ValidateAsync(string idToken, CancellationToken cancellationToken) =>
        Task.FromResult(tokens.TryGetValue(idToken, out var claims) ? claims : null);
}
