using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Evim_agent_bot.Auth;

public sealed record TelegramUser(long Id, string FirstName, string? LastName, string? Username)
{
    public string DisplayName => $"{FirstName} {LastName}".Trim();
}

/// <summary>
/// Checks the signed "initData" string that Telegram gives a Mini App, as described in
/// https://core.telegram.org/bots/webapps#validating-data-received-via-the-mini-app
/// </summary>
public static class TelegramInitData
{
    public static TelegramUser? Validate(string? initData, string botToken, TimeSpan maxAge)
    {
        if (string.IsNullOrWhiteSpace(initData)) return null;

        var fields = QueryHelpers.ParseQuery(initData);
        if (!fields.TryGetValue("hash", out var hashValues)) return null;
        var hash = hashValues.ToString();

        var dataCheckString = string.Join("\n",
            fields.Where(f => f.Key != "hash")
                  .OrderBy(f => f.Key, StringComparer.Ordinal)
                  .Select(f => $"{f.Key}={f.Value}"));

        var secretKey = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(botToken));
        var expected = HMACSHA256.HashData(secretKey, Encoding.UTF8.GetBytes(dataCheckString));

        byte[] given;
        try { given = Convert.FromHexString(hash); }
        catch (FormatException) { return null; }

        if (!CryptographicOperations.FixedTimeEquals(expected, given)) return null;

        if (!fields.TryGetValue("auth_date", out var authDateRaw) || !long.TryParse(authDateRaw, out var authDate))
            return null;
        if (DateTimeOffset.UtcNow - DateTimeOffset.FromUnixTimeSeconds(authDate) > maxAge) return null;

        if (!fields.TryGetValue("user", out var userJson)) return null;
        try
        {
            using var doc = JsonDocument.Parse(userJson.ToString());
            var u = doc.RootElement;
            return new TelegramUser(
                u.GetProperty("id").GetInt64(),
                u.TryGetProperty("first_name", out var fn) ? fn.GetString() ?? "" : "",
                u.TryGetProperty("last_name", out var ln) ? ln.GetString() : null,
                u.TryGetProperty("username", out var un) ? un.GetString() : null);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        {
            return null; // signed but not the shape we expect: refuse instead of failing with a server error
        }
    }
}
