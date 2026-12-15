using System.Buffers;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Ignis.Plugin.DevToolbox;

/// <summary>A labelled value, one row of an answer.</summary>
internal sealed record Labeled(string Label, string Value);

internal static class Hashing
{
    public static readonly IReadOnlyList<string> Algorithms = ["sha256", "sha1", "md5", "sha512"];

    public static string Label(string algorithm) => algorithm switch
    {
        "sha256" => "SHA-256",
        "sha1" => "SHA-1",
        "md5" => "MD5",
        "sha512" => "SHA-512",
        _ => throw new ArgumentException($"Unknown algorithm '{algorithm}'.", nameof(algorithm)),
    };

    /// <summary>Lower-case hex of the hash of the text's UTF-8 bytes.</summary>
    public static string Hex(string algorithm, string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        var hash = algorithm switch
        {
            "sha256" => SHA256.HashData(bytes),
            "sha1" => SHA1.HashData(bytes),
            "md5" => MD5.HashData(bytes),
            "sha512" => SHA512.HashData(bytes),
            _ => throw new ArgumentException($"Unknown algorithm '{algorithm}'.", nameof(algorithm)),
        };
        return Convert.ToHexStringLower(hash);
    }
}

internal static class Base64Codec
{
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static string Encode(string text) => Convert.ToBase64String(Encoding.UTF8.GetBytes(text));

    /// <summary>Decodes standard or URL-safe Base64, with or without padding, to UTF-8 text.</summary>
    public static bool TryDecode(string text, out string decoded)
    {
        decoded = "";
        var sb = new StringBuilder(text.Length + 3);
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c))
                continue;
            sb.Append(c switch { '-' => '+', '_' => '/', _ => c });
        }

        var clean = sb.ToString().TrimEnd('=');
        switch (clean.Length % 4)
        {
            case 1:
                return false;
            case 2:
                clean += "==";
                break;
            case 3:
                clean += "=";
                break;
        }

        var buffer = new byte[clean.Length / 4 * 3 + 3];
        if (!Convert.TryFromBase64String(clean, buffer, out var written))
            return false;

        try
        {
            decoded = StrictUtf8.GetString(buffer, 0, written);
            return true;
        }
        catch (DecoderFallbackException)
        {
            return false;
        }
    }
}

internal static class UrlCodec
{
    public static string Encode(string text) => Uri.EscapeDataString(text);

    /// <summary>Decodes percent-escapes; a stray '%' is left as it is.</summary>
    public static string Decode(string text) => Uri.UnescapeDataString(text);
}

/// <summary>The result of formatting: the text, or (when not Ok) where the JSON went wrong (1-based).</summary>
internal sealed record JsonOutcome(bool Ok, string Text, int Line, int Column);

internal static class JsonTool
{
    /// <summary>The 1-based column in UTF-16 characters of a position the parser gave as a byte offset in its line.</summary>
    private static int CharacterColumn(string json, int line, long bytePosition)
    {
        var start = 0;
        for (var i = 0; i < line; i++)
        {
            var next = json.IndexOf('\n', start);
            if (next < 0)
                break;
            start = next + 1;
        }

        var end = json.IndexOf('\n', start);
        var bytes = Encoding.UTF8.GetBytes(json.Substring(start, (end < 0 ? json.Length : end) - start));
        return Encoding.UTF8.GetCharCount(bytes, 0, (int)Math.Min(bytePosition, bytes.Length)) + 1;
    }

    private const int MaxDepth = 256;

    public static JsonOutcome Format(string json, bool minify)
    {
        try
        {
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = MaxDepth });
            var buffer = new ArrayBufferWriter<byte>(json.Length + json.Length / 4 + 16);
            using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions
            {
                Indented = !minify,
                IndentSize = 2,
                NewLine = "\n",
                MaxDepth = MaxDepth,
                Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
            }))
            {
                doc.RootElement.WriteTo(writer);
            }

            return new JsonOutcome(true, Encoding.UTF8.GetString(buffer.WrittenSpan), 0, 0);
        }
        catch (JsonException e)
        {
            var line = (int)(e.LineNumber ?? 0);
            return new JsonOutcome(false, e.Message, line + 1, CharacterColumn(json, line, e.BytePositionInLine ?? 0));
        }
        catch (InvalidOperationException)
        {
            // Parsed, but not writable: a string holds an unpaired surrogate escape. There is no position to name.
            return new JsonOutcome(false, "a string has an unpaired surrogate (an escape such as \\ud800 on its own)", 0, 0);
        }
    }
}

internal static class TimestampTool
{
    // Above this a number is milliseconds (as seconds it would be the year 5138).
    private const long MillisecondsAbove = 100_000_000_000;

    public static bool TryFromUnix(long number, TimeZoneInfo zone, out IReadOnlyList<Labeled> rows)
    {
        rows = [];
        DateTimeOffset moment;
        try
        {
            moment = (number > MillisecondsAbove || number < -MillisecondsAbove)
                ? DateTimeOffset.FromUnixTimeMilliseconds(number)
                : DateTimeOffset.FromUnixTimeSeconds(number);
        }
        catch (ArgumentOutOfRangeException)
        {
            return false;
        }

        rows = [new Labeled("UTC", Utc(moment)), new Labeled("Local", Local(moment, zone))];
        return true;
    }

    public static bool TryFromDate(string text, out IReadOnlyList<Labeled> rows)
    {
        rows = [];
        if (!DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var moment))
            return false;

        rows =
        [
            new Labeled("Unix seconds", moment.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
            new Labeled("Unix milliseconds", moment.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
        ];
        return true;
    }

    public static IReadOnlyList<Labeled> Now(DateTimeOffset now, TimeZoneInfo zone) =>
    [
        new Labeled("Unix seconds", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)),
        new Labeled("Unix milliseconds", now.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture)),
        new Labeled("UTC", Utc(now)),
        new Labeled("Local", Local(now, zone)),
    ];

    private static string Utc(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString(moment.Millisecond == 0 ? "yyyy-MM-dd'T'HH:mm:ss'Z'" : "yyyy-MM-dd'T'HH:mm:ss.fff'Z'",
            CultureInfo.InvariantCulture);

    private static string Local(DateTimeOffset moment, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(moment, zone)
            .ToString(moment.Millisecond == 0 ? "yyyy-MM-dd HH:mm:ss zzz" : "yyyy-MM-dd HH:mm:ss.fff zzz", CultureInfo.InvariantCulture);
}

internal readonly record struct Rgba(int R, int G, int B, int A = 255);

internal static class ColorTool
{
    public static bool TryParse(string text, out Rgba color)
    {
        color = default;
        text = text.Trim();
        return text.StartsWith('#') ? TryParseHex(text[1..], out color) : TryParseFunction(text, out color);
    }

    public static IReadOnlyList<Labeled> Format(Rgba c)
    {
        var (h, s, l) = ToHsl(c);
        var hasAlpha = c.A < 255;
        var alpha = (c.A / 255.0).ToString("0.##", CultureInfo.InvariantCulture);
        var hex = $"#{c.R:x2}{c.G:x2}{c.B:x2}" + (hasAlpha ? $"{c.A:x2}" : "");
        var rgb = hasAlpha ? $"rgba({c.R}, {c.G}, {c.B}, {alpha})" : $"rgb({c.R}, {c.G}, {c.B})";
        var hsl = hasAlpha ? $"hsla({h}, {s}%, {l}%, {alpha})" : $"hsl({h}, {s}%, {l}%)";
        return [new Labeled("Hex", hex), new Labeled("RGB", rgb), new Labeled("HSL", hsl)];
    }

    private static bool TryParseHex(string digits, out Rgba color)
    {
        color = default;
        if (digits.Length is not (3 or 4 or 6 or 8) || !digits.All(Uri.IsHexDigit))
            return false;

        if (digits.Length <= 4)
            digits = string.Concat(digits.Select(d => new string(d, 2)));

        int Byte(int i) => int.Parse(digits.AsSpan(i * 2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        color = new Rgba(Byte(0), Byte(1), Byte(2), digits.Length == 8 ? Byte(3) : 255);
        return true;
    }

    private static bool TryParseFunction(string text, out Rgba color)
    {
        color = default;
        var open = text.IndexOf('(');
        if (open < 0 || !text.EndsWith(')'))
            return false;

        var name = text[..open].Trim().ToLowerInvariant();
        var args = text[(open + 1)..^1].Split([',', ' ', '\t', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (args.Length is not (3 or 4))
            return false;

        var alpha = 255;
        if (args.Length == 4)
        {
            if (!TryNumber(args[3], out var a, out var percent))
                return false;
            a = percent ? a / 100 : a;
            if (a is < 0 or > 1)
                return false;
            alpha = (int)Math.Round(a * 255, MidpointRounding.AwayFromZero);
        }

        if (name is "rgb" or "rgba")
        {
            var parts = new int[3];
            for (var i = 0; i < 3; i++)
            {
                if (!TryNumber(args[i], out var v, out var percent) || percent || v is < 0 or > 255)
                    return false;
                parts[i] = (int)Math.Round(v, MidpointRounding.AwayFromZero);
            }

            color = new Rgba(parts[0], parts[1], parts[2], alpha);
            return true;
        }

        if (name is "hsl" or "hsla")
        {
            if (!TryNumber(args[0].Replace("deg", ""), out var h, out _)
                || !TryNumber(args[1], out var s, out _) || !TryNumber(args[2], out var l, out _)
                || s is < 0 or > 100 || l is < 0 or > 100)
                return false;

            var (r, g, b) = FromHsl(h, s / 100, l / 100);
            color = new Rgba(r, g, b, alpha);
            return true;
        }

        return false;
    }

    private static bool TryNumber(string text, out double value, out bool percent)
    {
        percent = text.EndsWith('%');
        if (percent)
            text = text[..^1];
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static (int R, int G, int B) FromHsl(double h, double s, double l)
    {
        h = ((h % 360) + 360) % 360;
        var c = (1 - Math.Abs(2 * l - 1)) * s;
        var x = c * (1 - Math.Abs(h / 60 % 2 - 1));
        var m = l - c / 2;
        var (r, g, b) = (int)(h / 60) switch
        {
            0 => (c, x, 0.0),
            1 => (x, c, 0.0),
            2 => (0.0, c, x),
            3 => (0.0, x, c),
            4 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        int Channel(double v) => (int)Math.Round((v + m) * 255, MidpointRounding.AwayFromZero);
        return (Channel(r), Channel(g), Channel(b));
    }

    private static (int H, int S, int L) ToHsl(Rgba c)
    {
        double r = c.R / 255.0, g = c.G / 255.0, b = c.B / 255.0;
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2;
        var d = max - min;
        double h = 0, s = 0;
        if (d > 0)
        {
            s = d / (1 - Math.Abs(2 * l - 1));
            h = max == r ? 60 * (((g - b) / d % 6 + 6) % 6)
                : max == g ? 60 * ((b - r) / d + 2)
                : 60 * ((r - g) / d + 4);
        }

        int Round(double v) => (int)Math.Round(v, MidpointRounding.AwayFromZero);
        return (Round(h) % 360, Round(s * 100), Round(l * 100));
    }
}

/// <summary>What a string costs on the wire once the SDK's JSON encoder has escaped it.</summary>
internal static class WireSize
{
    public static int Of(string text)
    {
        // An upper bound of the default encoder's output (the SDK's): quote, angle brackets, ampersand, apostrophe, plus, backtick
        // and every character past ASCII are written as \uXXXX (6 bytes; a surrogate pair is two of them).
        long total = 0;
        foreach (var c in text)
        {
            total += c switch
            {
                '\\' or '\n' or '\r' or '\t' or '\b' or '\f' => 2,
                < ' ' or '"' or '<' or '>' or '&' or '\'' or '+' or '`' or >= '\u007f' => 6,
                _ => 1,
            };
        }

        return (int)Math.Min(total, int.MaxValue);
    }
}
