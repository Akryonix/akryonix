using System.Collections.Concurrent;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Auth;

namespace Akryonix.BotIa.Api.Tests.Fakes;

/// <summary>Remitente determinista de pruebas: captura los mensajes sin enviar nada.</summary>
public sealed class FakeAuthEmailSender : IAuthEmailSender
{
    private readonly ConcurrentQueue<AuthEmailMessage> messages = new();

    public bool IsConfigured => true;

    public IReadOnlyCollection<AuthEmailMessage> Messages => messages.ToArray();

    public Task SendAsync(AuthEmailMessage message, CancellationToken cancellationToken)
    {
        messages.Enqueue(message);
        return Task.CompletedTask;
    }

    /// <summary>Último mensaje del propósito indicado para el destinatario, o <c>null</c>.</summary>
    public AuthEmailMessage? Last(string email, AccountTokenPurpose purpose) =>
        messages.Reverse().FirstOrDefault(m => m.To.Value == email.ToLowerInvariant() && m.Purpose == purpose);

    public int Count(string email) => messages.Count(m => m.To.Value == email.ToLowerInvariant());
}
