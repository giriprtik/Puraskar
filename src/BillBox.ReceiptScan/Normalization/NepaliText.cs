using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace BillBox.ReceiptScan.Normalization;

public static partial class NepaliText
{
    /// <summary>०१२३४५६७८९ → 0123456789. Everything else untouched.</summary>
    public static string ToAsciiDigits(string input)
    {
        var sb = new StringBuilder(input.Length);
        foreach (var ch in input)
            sb.Append(ch is >= '०' and <= '९' ? (char)('0' + (ch - '०')) : ch);
        return sb.ToString();
    }

    public static string? DigitsOnly(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var digits = new string(ToAsciiDigits(input).Where(char.IsAsciiDigit).ToArray());
        return digits.Length == 0 ? null : digits;
    }

    /// <summary>"रू 1,150/-", "Rs. 1150", "१,१५०", "2 pic" → number. Returns null if no number found.</summary>
    public static decimal? ParseAmount(string? input)
    {
        if (string.IsNullOrWhiteSpace(input)) return null;
        var s = ToAsciiDigits(input).Replace(",", "");
        var m = NumberRegex().Match(s);
        return m.Success && decimal.TryParse(m.Value, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>For template matching: lower-case, no spaces/dots/punctuation.</summary>
    public static string NameKey(string? input) =>
        string.IsNullOrWhiteSpace(input)
            ? ""
            : new string(input.ToLowerInvariant().Where(c => char.IsLetterOrDigit(c) || char.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark).ToArray());

    [GeneratedRegex(@"-?\d+(\.\d+)?")]
    private static partial Regex NumberRegex();
}

/// <summary>Models sometimes return "1,150" or "रू 150" instead of a number. Accept both.</summary>
public sealed class LenientDecimalConverter : JsonConverter<decimal?>
{
    public override bool HandleNull => true;

    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.Number => reader.GetDecimal(),
            JsonTokenType.String => NepaliText.ParseAmount(reader.GetString()),
            _ => throw new JsonException($"Expected number, got {reader.TokenType}")
        };

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else writer.WriteNumberValue(value.Value);
    }
}

public sealed class LenientIntConverter : JsonConverter<int?>
{
    public override bool HandleNull => true;

    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        reader.TokenType switch
        {
            JsonTokenType.Null => null,
            JsonTokenType.Number => reader.TryGetInt32(out var i) ? i : (int)Math.Round(reader.GetDouble()),
            JsonTokenType.String => NepaliText.ParseAmount(reader.GetString()) is { } d ? (int)d : null,
            _ => throw new JsonException($"Expected integer, got {reader.TokenType}")
        };

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is null) writer.WriteNullValue(); else writer.WriteNumberValue(value.Value);
    }
}
