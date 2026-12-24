using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace Akryonix.BotIa.Api.Tests.Auth;

/// <summary>Utilidades de las pruebas HTTP de autenticación.</summary>
internal static class AuthApi
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    public static Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object? body = null, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(body ?? new { }, options: Json),
        };
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? bearer = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (bearer is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
        }

        return client.SendAsync(request);
    }

    public static async Task<JsonDocument> ReadAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync());

    /// <summary>Firma un JWT con control total de los claims (para probar la validación).</summary>
    public static string Token(
        Guid? sub,
        Guid? sid,
        Guid? tid = null,
        Guid? mid = null,
        int? sv = 0,
        string issuer = "akryonix-api",
        string audience = "akryonix-dashboard",
        DateTime? expires = null,
        string? key = null,
        string algorithm = SecurityAlgorithms.HmacSha256,
        IDictionary<string, object>? extra = null,
        bool sign = true)
    {
        var claims = new Dictionary<string, object> { ["jti"] = Guid.NewGuid().ToString() };
        if (sub is not null) claims["sub"] = sub.Value.ToString();
        if (sid is not null) claims["sid"] = sid.Value.ToString();
        if (tid is not null) claims["tid"] = tid.Value.ToString();
        if (mid is not null) claims["mid"] = mid.Value.ToString();
        if (sv is not null) claims["sv"] = sv.Value;
        foreach (var pair in extra ?? new Dictionary<string, object>())
        {
            claims[pair.Key] = pair.Value;
        }

        var descriptor = new SecurityTokenDescriptor
        {
            Issuer = issuer,
            Audience = audience,
            NotBefore = DateTime.UtcNow.AddHours(-2),
            Expires = expires ?? DateTime.UtcNow.AddMinutes(10),
            Claims = claims,
        };
        if (sign)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(key ?? CustomWebApplicationFactory.SigningKey);
            descriptor.SigningCredentials = new SigningCredentials(new SymmetricSecurityKey(bytes), algorithm);
        }

        return new JsonWebTokenHandler().CreateToken(descriptor);
    }

    /// <summary>Lee los claims de un JWT sin validarlo.</summary>
    public static JsonWebToken Read(string token) => new(token);
}
