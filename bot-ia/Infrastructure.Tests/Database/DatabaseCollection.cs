namespace Akryonix.BotIa.Infrastructure.Tests.Database;

/// <summary>Agrupa las pruebas que comparten la conexión a la base local.</summary>
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<DatabaseFixture>
{
    public const string Name = "Database";
}
