using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Core.Contacts;

namespace Akryonix.BotIa.Core.Tests.Orchestration.Fakes;

/// <summary>Repositorio de contactos en memoria para pruebas.</summary>
public sealed class FakeContactRepository : IContactRepository
{
    public List<Contact> Contacts { get; } = [];

    public Task<Contact> GetOrCreateAsync(
        Guid tenantId,
        Guid channelId,
        string externalUserId,
        string? fullName,
        string? phone,
        CancellationToken cancellationToken)
    {
        var index = Contacts.FindIndex(c =>
            c.TenantId == tenantId && c.ChannelId == channelId && c.ExternalUserId == externalUserId);

        if (index < 0)
        {
            var created = new Contact
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                ChannelId = channelId,
                ExternalUserId = externalUserId,
                FullName = fullName,
                Phone = phone,
            };
            Contacts.Add(created);
            return Task.FromResult(created);
        }

        var updated = Contacts[index] with
        {
            FullName = fullName ?? Contacts[index].FullName,
            Phone = phone ?? Contacts[index].Phone,
        };
        Contacts[index] = updated;
        return Task.FromResult(updated);
    }
}
