using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Evim_agent_bot.Auth;
using Evim_agent_bot.Bot;
using Evim_agent_bot.Models;
using Evim_agent_bot.Services;
using Xunit;

namespace Evim_agent_bot.Tests;

public class PhoneNumberTests
{
    [Theory]
    [InlineData("901234567", "+998901234567")]
    [InlineData("90 123 45 67", "+998901234567")]
    [InlineData("+998 90 123-45-67", "+998901234567")]
    [InlineData("998901234567", "+998901234567")]
    [InlineData("(90) 123-45-67", "+998901234567")]
    public void Normalizes_uzbek_numbers(string input, string expected) =>
        Assert.Equal(expected, PhoneNumber.NormalizeUz(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("12345678")]        // 8 digits
    [InlineData("79161234567")]     // Russian number
    [InlineData("+998+998901234567")] // typed twice
    [InlineData("abc")]
    public void Rejects_other_input(string? input) => Assert.Null(PhoneNumber.NormalizeUz(input));

    [Fact]
    public void Last9_matches_any_format() =>
        Assert.Equal(PhoneNumber.Last9Digits("+998 (90) 123-45-67"), PhoneNumber.Last9Digits("901234567"));
}

public class GeoTests
{
    static ShopSummary Shop(long id, double lat, double lng) =>
        new(id, "s" + id, lat, lng, null, 0, null, null, null, null, DateTime.UtcNow, 14, null, null, null, null, null);

    [Fact]
    public void Distance_of_one_degree_of_latitude_is_about_111_km() =>
        Assert.InRange(Geo.DistanceM(41, 69, 42, 69), 111_000, 111_400);

    [Fact]
    public void Distance_to_itself_is_zero() => Assert.Equal(0, Geo.DistanceM(41.3, 69.28, 41.3, 69.28), 6);

    [Fact]
    public void Point_in_polygon()
    {
        double[][] square = [[69.0, 41.0], [70.0, 41.0], [70.0, 42.0], [69.0, 42.0]]; // [lng, lat]
        Assert.True(Geo.InPolygon(41.5, 69.5, square));
        Assert.False(Geo.InPolygon(42.5, 69.5, square));
        Assert.False(Geo.InPolygon(41.5, 68.5, square));
    }

    [Fact]
    public void Tashkent_box()
    {
        Assert.True(Geo.InTashkent(41.31, 69.28));
        Assert.False(Geo.InTashkent(39.65, 66.96)); // Samarkand
    }

    [Fact]
    public void Route_goes_to_the_nearest_stop_each_time()
    {
        var order = Geo.NearestNeighbourOrder([Shop(1, 41.30, 69.30), Shop(2, 41.10, 69.10), Shop(3, 41.20, 69.20)], 41.0, 69.0);
        Assert.Equal([2L, 3L, 1L], order.Select(s => s.Id));
    }

    [Fact]
    public void Route_link_uses_dots_whatever_the_server_language()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ru-RU"); // decimal comma
            var url = Geo.YandexRouteUrl(41.5, 69.25, [Shop(1, 41.3, 69.28)]);
            Assert.Equal("https://yandex.uz/maps/?rtt=auto&rtext=41.500000,69.250000~41.300000,69.280000", url);
        }
        finally { CultureInfo.CurrentCulture = before; }
    }

    [Fact]
    public void Route_link_keeps_at_most_8_stops()
    {
        var stops = Enumerable.Range(1, 20).Select(i => Shop(i, 41 + i / 100.0, 69));
        Assert.Equal(9, Geo.YandexRouteUrl(41, 69, stops).Split('~').Length); // start + 8
    }
}

public class DayPlanTests
{
    [Fact]
    public void Iso_weekday_monday_is_1_sunday_is_7()
    {
        Assert.Equal(1, DayPlan.IsoWeekday(new DateOnly(2026, 12, 7)));
        Assert.Equal(7, DayPlan.IsoWeekday(new DateOnly(2026, 12, 13)));
    }

    [Fact]
    public void Priority_a_comes_first()
    {
        Assert.True(DayPlan.PriorityWeight("A") < DayPlan.PriorityWeight("B"));
        Assert.True(DayPlan.PriorityRank("A") < DayPlan.PriorityRank("C"));
        Assert.Equal(7, Priorities.DefaultEveryDays("A"));
        Assert.Equal(14, Priorities.DefaultEveryDays(null));
        Assert.Equal(30, Priorities.DefaultEveryDays("C"));
    }
}

public class TelegramInitDataTests
{
    public const string Token = "123:test";

    /// <summary>Signs initData the way Telegram does.</summary>
    public static string Sign(string token, long authDate, string? userJson, Dictionary<string, string>? extra = null)
    {
        var fields = new Dictionary<string, string> { ["auth_date"] = authDate.ToString(), ["query_id"] = "AAE1" };
        if (userJson is not null) fields["user"] = userJson;
        foreach (var (k, v) in extra ?? []) fields[k] = v;
        var check = string.Join("\n", fields.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => $"{f.Key}={f.Value}"));
        var secret = HMACSHA256.HashData(Encoding.UTF8.GetBytes("WebAppData"), Encoding.UTF8.GetBytes(token));
        var hash = Convert.ToHexString(HMACSHA256.HashData(secret, Encoding.UTF8.GetBytes(check))).ToLowerInvariant();
        return string.Join("&", fields.Append(new("hash", hash)).Select(f => $"{f.Key}={Uri.EscapeDataString(f.Value)}"));
    }

    static long Now => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
    const string Ali = """{"id":42,"first_name":"Ali","last_name":"Valiyev","username":"ali","language_code":"uz"}""";

    [Fact]
    public void Accepts_signed_data()
    {
        var user = TelegramInitData.Validate(Sign(Token, Now, Ali), Token, TimeSpan.FromHours(24));
        Assert.NotNull(user);
        Assert.Equal(42, user.Id);
        Assert.Equal("Ali Valiyev", user.DisplayName);
    }

    [Fact]
    public void Accepts_unicode_names() =>
        Assert.Equal("Алишер Ўзбек", TelegramInitData.Validate(
            Sign(Token, Now, """{"id":7,"first_name":"Алишер","last_name":"Ўзбек"}"""), Token, TimeSpan.FromHours(1))?.DisplayName);

    [Fact]
    public void Accepts_newer_fields_such_as_signature() =>
        Assert.NotNull(TelegramInitData.Validate(Sign(Token, Now, Ali, new() { ["signature"] = "abc-_x" }), Token, TimeSpan.FromHours(1)));

    [Fact]
    public void Rejects_another_bots_data() =>
        Assert.Null(TelegramInitData.Validate(Sign("999:other", Now, Ali), Token, TimeSpan.FromHours(24)));

    [Fact]
    public void Rejects_a_changed_user()
    {
        var data = Sign(Token, Now, Ali).Replace("%22id%22%3A42", "%22id%22%3A43");
        Assert.Null(TelegramInitData.Validate(data, Token, TimeSpan.FromHours(24)));
    }

    [Fact]
    public void Rejects_old_data() =>
        Assert.Null(TelegramInitData.Validate(Sign(Token, Now - 25 * 3600, Ali), Token, TimeSpan.FromHours(24)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("auth_date=1&hash=zz")]
    [InlineData("user=%7B%7D")]
    public void Rejects_garbage(string? data) => Assert.Null(TelegramInitData.Validate(data, Token, TimeSpan.FromHours(24)));

    [Theory]
    [InlineData("{not json")]
    [InlineData("""{"first_name":"no id"}""")]
    [InlineData("""{"id":"42"}""")]
    [InlineData("[]")]
    public void Rejects_signed_but_broken_user(string userJson) =>
        Assert.Null(TelegramInitData.Validate(Sign(Token, Now, userJson), Token, TimeSpan.FromHours(24)));

    [Fact]
    public void Rejects_missing_user() => Assert.Null(TelegramInitData.Validate(Sign(Token, Now, null), Token, TimeSpan.FromHours(24)));
}

public class BotTextTests
{
    [Theory]
    [InlineData("нет")]
    [InlineData("НЕТ")]
    [InlineData("yo'q")]
    [InlineData("yo‘q")]
    [InlineData("-")]
    public void Skip_words(string word) => Assert.Contains(word, BotText.SkipWords);

    [Theory]
    [InlineData("ru")]
    [InlineData("uz")]
    public void Every_text_formats(string lang)
    {
        // Each text takes up to 5 values; a wrong {n} in a translation throws FormatException.
        foreach (var key in new[] { "no_access", "welcome", "open_app", "menu_button", "choose_lang", "lang_set", "cancelled",
                     "nothing_to_cancel", "location_received", "nearby_warning", "name_invalid", "ask_phone", "phone_invalid",
                     "ask_contact_name", "ask_notes", "ask_status", "status_hint", "status_0", "status_1", "status_2",
                     "ask_photo", "save_error", "saved", "reminder" })
            Assert.False(string.IsNullOrWhiteSpace(BotText.Get(key, lang, "a", "b", "c", "d", "e")), key);
    }
}
