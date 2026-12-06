using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Conversations;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Repositorio de conversaciones en memoria para pruebas.</summary>
public sealed class FakeConversationRepository : IConversationRepository
{
    public List<Conversation> Conversations { get; } = [];

    public int AddCount { get; private set; }

    public Task<Conversation?> GetLatestAsync(
        Guid tenantId, Guid channelId, Guid contactId, CancellationToken cancellationToken)
    {
        var latest = Conversations.LastOrDefault(c =>
            c.TenantId == tenantId && c.ChannelId == channelId && c.ContactId == contactId);

        return Task.FromResult(latest);
    }

    public Task AddAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        Conversations.Add(conversation);
        AddCount++;
        return Task.CompletedTask;
    }

    public Task UpdateAsync(Conversation conversation, CancellationToken cancellationToken)
    {
        var index = Conversations.FindIndex(c => c.Id == conversation.Id);
        if (index < 0)
        {
            throw new InvalidOperationException("La conversación no existe.");
        }

        Conversations[index] = conversation;
        return Task.CompletedTask;
    }
}
