using Akryonix.BotIa.Infrastructure.Contacts;
using Akryonix.BotIa.Infrastructure.Tests.Database;

namespace Akryonix.BotIa.Infrastructure.Tests.Contacts;

/// <summary>
/// Pruebas de integración del repositorio de contactos contra la base local de Docker.
/// Cada contacto creado se borra al terminar la prueba.
/// </summary>
[Collection(DatabaseCollection.Name)]
[Trait("Category", "Integration")]
public class PostgresContactRepositoryTests(DatabaseFixture database)
{
    private PostgresContactRepository CreateRepository() => new(database.DataSource);

    private static string NewExternalUserId() => $"test-{Guid.NewGuid():N}";

    [Fact]
    public async Task GetOrCreateAsync_NewCustomer_CreatesTheContact()
    {
        var externalUserId = NewExternalUserId();

        var contact = await CreateRepository().GetOrCreateAsync(
            SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, "Ana", "593991234567", CancellationToken.None);

        try
        {
            Assert.NotEqual(Guid.Empty, contact.Id);
            Assert.Equal(SeedData.QuitoTenantId, contact.TenantId);
            Assert.Equal(SeedData.QuitoChannelId, contact.ChannelId);
            Assert.Equal(externalUserId, contact.ExternalUserId);
            Assert.Equal("Ana", contact.FullName);
            Assert.Equal("593991234567", contact.Phone);
        }
        finally
        {
            await TestContact.DeleteAsync(database.DataSource, contact.TenantId, contact.Id);
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_SameCustomerTwice_ReturnsTheSameContact()
    {
        var repository = CreateRepository();
        var externalUserId = NewExternalUserId();

        var first = await repository.GetOrCreateAsync(
            SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, "Ana", null, CancellationToken.None);

        try
        {
            var second = await repository.GetOrCreateAsync(
                SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, null, null, CancellationToken.None);

            Assert.Equal(first.Id, second.Id);
            Assert.Equal("Ana", second.FullName); // sin nombre nuevo, se conserva el anterior
        }
        finally
        {
            await TestContact.DeleteAsync(database.DataSource, first.TenantId, first.Id);
        }
    }

    [Fact]
    public async Task GetOrCreateAsync_NewProfileName_UpdatesTheName()
    {
        var repository = CreateRepository();
        var externalUserId = NewExternalUserId();

        var first = await repository.GetOrCreateAsync(
            SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, "Ana", null, CancellationToken.None);

        try
        {
            var second = await repository.GetOrCreateAsync(
                SeedData.QuitoTenantId, SeedData.QuitoChannelId, externalUserId, "Ana María", null, CancellationToken.None);

            Assert.Equal(first.Id, second.Id);
            Assert.Equal("Ana María", second.FullName);
        }
        finally
        {
            await TestContact.DeleteAsync(database.DataSource, first.TenantId, first.Id);
        }
    }
}
