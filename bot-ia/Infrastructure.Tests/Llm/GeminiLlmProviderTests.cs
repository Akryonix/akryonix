using System.Text.Json;
using Akryonix.BotIa.Core.Abstractions;
using Akryonix.BotIa.Infrastructure.Llm;
using Akryonix.BotIa.Infrastructure.Tests.Fakes;

namespace Akryonix.BotIa.Infrastructure.Tests.Llm;

public class GeminiLlmProviderTests
{
    private const string ResponseJson = """
        {
          "candidates": [
            { "content": { "parts": [{ "text": "Claro, tenemos pan." }] } }
          ],
          "usageMetadata": {
            "promptTokenCount": 42,
            "candidatesTokenCount": 9,
            "totalTokenCount": 51
          }
        }
        """;

    [Fact]
    public async Task GenerateAsync_ValidRequest_UsesOfficialFieldsAndReturnsRealTokens()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(GeminiLlmProvider.BaseAddress),
        };
        var provider = new GeminiLlmProvider(client, new GeminiOptions { ApiKey = "test-key" });

        var response = await provider.GenerateAsync(
            new LlmRequest(
                "gemini",
                "gemini-2.5-flash",
                "Eres un vendedor.",
                "friendly",
                "Quiero pan"),
            CancellationToken.None);

        Assert.Equal("Claro, tenemos pan.", response.Text);
        Assert.Equal(42, response.InputTokens);
        Assert.Equal(9, response.OutputTokens);
        Assert.Equal("test-key", handler.ApiKey);
        Assert.Equal(
            "https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent",
            handler.RequestUri!.ToString());

        using var body = JsonDocument.Parse(handler.RequestBody!);
        Assert.Equal(
            "Eres un vendedor.\n\nTono solicitado: friendly.",
            body.RootElement.GetProperty("systemInstruction").GetProperty("parts")[0]
                .GetProperty("text").GetString());
        Assert.Equal(
            "Quiero pan",
            body.RootElement.GetProperty("contents")[0].GetProperty("parts")[0]
                .GetProperty("text").GetString());
        Assert.Equal(
            "user",
            body.RootElement.GetProperty("contents")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task GenerateAsync_WithoutApiKey_ThrowsClearException()
    {
        var handler = new RecordingHttpMessageHandler(ResponseJson);
        using var client = new HttpClient(handler)
        {
            BaseAddress = new Uri(GeminiLlmProvider.BaseAddress),
        };
        var provider = new GeminiLlmProvider(client, new GeminiOptions());

        var exception = await Assert.ThrowsAsync<LlmProviderException>(() => provider.GenerateAsync(
            new LlmRequest("gemini", "gemini-2.5-flash", "Prompt", "friendly", "Hola"),
            CancellationToken.None));

        Assert.Contains("Gemini:ApiKey", exception.Message);
    }
}
