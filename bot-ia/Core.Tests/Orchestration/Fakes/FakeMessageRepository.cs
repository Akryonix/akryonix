using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Messages;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Repositorio de mensajes en memoria para pruebas. Descarta ids externos repetidos.</summary>
public sealed class FakeMessageRepository : IMessageRepository
{
    public List<Message> Messages { get; } = [];

    public Task<bool> AddAsync(Message message, CancellationToken cancellationToken)
    {
        if (message.ExternalMessageId is { } externalId &&
            Messages.Any(m => m.TenantId == message.TenantId && m.ExternalMessageId == externalId))
        {
            return Task.FromResult(false);
        }

        Messages.Add(message);
        return Task.FromResult(true);
    }

    public Task<bool> ExistsByExternalIdAsync(Guid tenantId, string externalMessageId, CancellationToken cancellationToken) =>
        Task.FromResult(Messages.Any(m => m.TenantId == tenantId && m.ExternalMessageId == externalMessageId));

    public Task<IReadOnlyList<Message>> ListByConversationAsync(
        Guid tenantId, Guid conversationId, CancellationToken cancellationToken)
    {
        IReadOnlyList<Message> result = Messages
            .Where(m => m.TenantId == tenantId && m.ConversationId == conversationId)
            .OrderBy(m => m.CreatedAt)
            .ToList();

        return Task.FromResult(result);
    }

    public Task<IReadOnlyList<Message>> ListRecentByConversationAsync(
        Guid tenantId, Guid conversationId, int limit, CancellationToken cancellationToken)
    {
        var all = Messages
            .Where(m => m.TenantId == tenantId && m.ConversationId == conversationId)
            .OrderBy(m => m.CreatedAt)
            .ToList();

        IReadOnlyList<Message> result = all.Skip(Math.Max(0, all.Count - limit)).ToList();
        return Task.FromResult(result);
    }
}
