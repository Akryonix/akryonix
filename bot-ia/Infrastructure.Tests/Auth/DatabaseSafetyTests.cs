using Akryonix.BotIa.Infrastructure.Tests.Database;

namespace Akryonix.BotIa.Infrastructure.Tests.Auth;

public class DatabaseSafetyTests
{
    [Theory]
    [InlineData("Host=db.example.com;Database=akryonix;Username=test")]
    [InlineData("Host=localhost,db.example.com;Database=akryonix;Username=test")]
    public void ValidateLocalConnectionString_RemoteHost_IsRejected(string connectionString)
    {
        var exception = Assert.Throws<InvalidOperationException>(
            () => DatabaseFixture.ValidateLocalConnectionString(connectionString));

        Assert.Contains("solo pueden conectarse a PostgreSQL local", exception.Message);
    }

    [Theory]
    [InlineData(
        "Host=localhost;Port=5433;Database=akryonix;Username=admin",
        "Host=localhost;Port=5434;Database=akryonix;Username=app")]
    [InlineData(
        "Host=localhost;Port=5433;Database=akryonix;Username=admin",
        "Host=127.0.0.1;Port=5433;Database=otra;Username=app")]
    public void ValidateSameTarget_DifferentInstanceOrDatabase_IsRejected(
        string administrativeConnectionString,
        string applicationConnectionString)
    {
        var exception = Assert.Throws<InvalidOperationException>(() => AdminDatabase.ValidateSameTarget(
            administrativeConnectionString,
            applicationConnectionString));

        Assert.Contains("misma instancia y base PostgreSQL local", exception.Message);
    }
}
