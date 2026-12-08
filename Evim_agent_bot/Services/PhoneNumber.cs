using System.Text.RegularExpressions;

namespace Evim_agent_bot.Services;

public static partial class PhoneNumber
{
    [GeneratedRegex(@"\D")]
    private static partial Regex NonDigits();

    /// <summary>
    /// Turns "90 123 45 67", "901234567", "+998 90 123-45-67" or "998901234567" into "+998901234567".
    /// Returns null when the input is not a valid Uzbek number.
    /// </summary>
    public static string? NormalizeUz(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = NonDigits().Replace(input, "");
        if (digits.Length == 12 && digits.StartsWith("998")) digits = digits[3..];
        return digits.Length == 9 ? "+998" + digits : null;
    }

    /// <summary>Last 9 digits, used to match numbers stored in different formats.</summary>
    public static string? Last9Digits(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = NonDigits().Replace(input, "");
        return digits.Length >= 9 ? digits[^9..] : null;
    }
}
