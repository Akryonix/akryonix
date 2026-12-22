using System.Security.Cryptography;
using System.Text;
using Akryonix.BotIa.Core.Webhooks;

namespace Akryonix.BotIa.Core.Tests.Webhooks;

public class TelegramWebhookUpdateTests
{
    private static ReadOnlyMemory<byte> Bytes(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public void Parse_ValidBody_ReturnsUpdateWithHashOfOriginalBytes()
    {
        const string json = """{ "update_id": 42, "message": { "text": "Hola" } }""";

        var update = TelegramWebhookUpdate.Parse(Bytes(json));

        Assert.Equal(42, update.UpdateId);
        Assert.Equal(json, update.PayloadJson);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))), update.PayloadHash);
        Assert.Equal(64, update.PayloadHash.Length);
    }

    [Fact]
    public void Parse_SameJsonWithDifferentBytes_ProducesDifferentHash()
    {
        var compact = TelegramWebhookUpdate.Parse(Bytes("""{"update_id":1}"""));
        var spaced = TelegramWebhookUpdate.Parse(Bytes("""{"update_id": 1}"""));

        Assert.NotEqual(compact.PayloadHash, spaced.PayloadHash);
    }

    [Fact]
    public void Parse_IdenticalBodies_ProduceSameHash()
    {
        Assert.Equal(
            TelegramWebhookUpdate.Parse(Bytes("""{"update_id":7}""")).PayloadHash,
            TelegramWebhookUpdate.Parse(Bytes("""{"update_id":7}""")).PayloadHash);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{no es json")]
    [InlineData("[1,2]")]
    [InlineData("\"texto\"")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"update_id":"12"}""")]
    [InlineData("""{"update_id":null}""")]
    [InlineData("""{"update_id":-1}""")]
    [InlineData("""{"update_id":1.5}""")]
    [InlineData("""{"update_id":99999999999999999999}""")]
    public void Parse_InvalidBody_Throws(string json) =>
        Assert.Throws<WebhookValidationException>(() => TelegramWebhookUpdate.Parse(Bytes(json)));

    [Fact]
    public void Parse_EmptyBytes_Throws() =>
        Assert.Throws<WebhookValidationException>(() => TelegramWebhookUpdate.Parse(ReadOnlyMemory<byte>.Empty));

    [Fact]
    public void Parse_InvalidUtf8_Throws() =>
        Assert.Throws<WebhookValidationException>(() =>
            TelegramWebhookUpdate.Parse(new byte[] { 0x7B, 0x22, 0xFF, 0xFE, 0x22, 0x3A, 0x31, 0x7D }));

    [Fact]
    public void Parse_BodyOverOneMebibyte_Throws()
    {
        var body = new byte[TelegramWebhookUpdate.MaxBodyBytes + 1];

        Assert.Throws<WebhookValidationException>(() => TelegramWebhookUpdate.Parse(body));
    }

    [Fact]
    public void Parse_BodyExactlyAtLimit_IsAccepted()
    {
        var prefix = """{"update_id":1,"pad":""";
        var padding = TelegramWebhookUpdate.MaxBodyBytes - prefix.Length - 3;
        var json = $"{prefix}\"{new string('a', padding)}\"}}";
        Assert.Equal(TelegramWebhookUpdate.MaxBodyBytes, Encoding.UTF8.GetByteCount(json));

        Assert.Equal(1, TelegramWebhookUpdate.Parse(Bytes(json)).UpdateId);
    }

    [Fact]
    public void ToString_DoesNotIncludePayload()
    {
        var update = TelegramWebhookUpdate.Parse(Bytes("""{"update_id":1,"secreto":"abc123"}"""));

        Assert.DoesNotContain("abc123", update.ToString());
    }
}
