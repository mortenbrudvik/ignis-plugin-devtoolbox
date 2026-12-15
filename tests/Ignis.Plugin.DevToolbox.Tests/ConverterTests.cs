using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Shouldly;

namespace Ignis.Plugin.DevToolbox.Tests;

public class HashingTests
{
    [Theory]
    [InlineData("sha256", "abc", "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad")]
    [InlineData("sha256", "", "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855")]
    [InlineData("sha1", "abc", "a9993e364706816aba3e25717850c26c9cd0d89d")]
    [InlineData("md5", "abc", "900150983cd24fb0d6963f7d28e17f72")]
    [InlineData("md5", "", "d41d8cd98f00b204e9800998ecf8427e")]
    [InlineData("sha512", "abc",
        "ddaf35a193617abacc417349ae20413112e6fa4e89a97ea20a9eeee64b55d39a2192992a274fc1a836ba3c23a3feebbd454d4423643ce80e2a9ac94fa54ca49f")]
    public void Known_vectors(string algorithm, string text, string expected) =>
        Hashing.Hex(algorithm, text).ShouldBe(expected);

    [Fact]
    public void Text_is_hashed_as_utf8()
    {
        Hashing.Hex("sha256", "ø").ShouldBe(Convert.ToHexStringLower(SHA256.HashData([0xC3, 0xB8])));
        Hashing.Hex("sha256", "😀").ShouldBe(Convert.ToHexStringLower(SHA256.HashData([0xF0, 0x9F, 0x98, 0x80])));
    }

    [Fact]
    public void An_unknown_algorithm_is_refused() =>
        Should.Throw<ArgumentException>(() => Hashing.Hex("crc32", "abc"));

    [Fact]
    public void Labels_are_readable()
    {
        Hashing.Label("sha256").ShouldBe("SHA-256");
        Hashing.Label("sha1").ShouldBe("SHA-1");
        Hashing.Label("md5").ShouldBe("MD5");
        Hashing.Label("sha512").ShouldBe("SHA-512");
    }

    [Fact]
    public void A_large_text_is_hashed_quickly()
    {
        var text = new string('x', 5_000_000);
        var watch = Stopwatch.StartNew();
        Hashing.Hex("sha512", text).Length.ShouldBe(128);
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }
}

public class Base64Tests
{
    [Theory]
    [InlineData("Hello", "SGVsbG8=")]
    [InlineData("", "")]
    [InlineData("ø", "w7g=")]
    [InlineData("😀", "8J+YgA==")]
    public void Encodes_utf8(string text, string expected) => Base64Codec.Encode(text).ShouldBe(expected);

    [Theory]
    [InlineData("SGVsbG8=", "Hello")]
    [InlineData("SGVsbG8", "Hello")]
    [InlineData("w7g", "ø")]
    [InlineData("8J+YgA", "😀")]
    [InlineData("  SGVs\nbG8=  ", "Hello")]
    [InlineData("Pz8-", "??>")]
    [InlineData("Pz8+", "??>")]
    [InlineData("Pz8_", "???")]
    public void Decodes_standard_and_url_safe_with_or_without_padding(string input, string expected)
    {
        Base64Codec.TryDecode(input, out var text).ShouldBeTrue();
        text.ShouldBe(expected);
    }

    [Theory]
    [InlineData("!!!")]
    [InlineData("A")]
    [InlineData("SGVsbG8=x")]
    [InlineData("gA==")] // a lone 0x80 is not UTF-8
    public void Invalid_input_is_refused(string input)
    {
        Base64Codec.TryDecode(input, out var text).ShouldBeFalse();
        text.ShouldBe("");
    }

    [Fact]
    public void Round_trips_unicode()
    {
        const string text = "Blåbærsyltetøy 😀 日本語\r\nline two";
        Base64Codec.TryDecode(Base64Codec.Encode(text), out var back).ShouldBeTrue();
        back.ShouldBe(text);
    }
}

public class UrlCodecTests
{
    [Fact]
    public void Encodes_reserved_and_non_ascii()
    {
        UrlCodec.Encode("a b&c=ø").ShouldBe("a%20b%26c%3D%C3%B8");
        UrlCodec.Encode("😀").ShouldBe("%F0%9F%98%80");
        UrlCodec.Encode("").ShouldBe("");
    }

    [Fact]
    public void Decodes_and_round_trips()
    {
        UrlCodec.Decode("a%20b%26c%3D%C3%B8").ShouldBe("a b&c=ø");
        const string text = "x y/z?q=1&r=ø😀%";
        UrlCodec.Decode(UrlCodec.Encode(text)).ShouldBe(text);
    }

    [Fact]
    public void A_stray_percent_is_left_alone() => UrlCodec.Decode("100%").ShouldBe("100%");
}

public class JsonToolTests
{
    [Fact]
    public void Formats_with_two_spaces_and_keeps_order_and_number_text()
    {
        var result = JsonTool.Format("{\"b\":1,\"a\":[1,2.50,1e3,-0.0],\"c\":{\"d\":null,\"e\":true}}", false);

        result.Ok.ShouldBeTrue();
        result.Text.ShouldBe(
            "{\n  \"b\": 1,\n  \"a\": [\n    1,\n    2.50,\n    1e3,\n    -0.0\n  ],\n  \"c\": {\n    \"d\": null,\n    \"e\": true\n  }\n}");
    }

    [Fact]
    public void Minifies()
    {
        var pretty = JsonTool.Format("{\"b\":1,\"a\":[1,2.50,1e3]}", false).Text;
        var min = JsonTool.Format(pretty, true);

        min.Ok.ShouldBeTrue();
        min.Text.ShouldBe("{\"b\":1,\"a\":[1,2.50,1e3]}");
    }

    [Fact]
    public void Empty_containers_stay_compact()
    {
        JsonTool.Format("{}", false).Text.ShouldBe("{}");
        JsonTool.Format(" [ ] ", false).Text.ShouldBe("[]");
    }

    [Fact]
    public void Unicode_is_not_escaped()
    {
        var result = JsonTool.Format("{\"k\":\"ø😀 <b> \\n\"}", false);

        result.Text.ShouldBe("{\n  \"k\": \"ø😀 <b> \\n\"\n}");
    }

    [Fact]
    public void Invalid_json_names_the_position()
    {
        var result = JsonTool.Format("{\n  \"a\": 1,\n  \"b\": }\n}", false);

        result.Ok.ShouldBeFalse();
        result.Line.ShouldBe(3);
        result.Column.ShouldBeGreaterThan(0);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{\"a\":1,}")]
    [InlineData("{\"a\":1} x")]
    [InlineData("// c\n{}")]
    public void Not_json_is_refused(string text)
    {
        var result = JsonTool.Format(text, false);

        result.Ok.ShouldBeFalse();
        result.Line.ShouldBeGreaterThan(0);
    }

    [Fact]
    public void A_scalar_is_valid_json() => JsonTool.Format("  42 ", false).Text.ShouldBe("42");

    [Fact]
    public void One_megabyte_is_formatted_in_under_a_second()
    {
        var sb = new StringBuilder("[");
        for (var i = 0; sb.Length < 1_000_000; i++)
            sb.Append(i == 0 ? "" : ",").Append("{\"id\":").Append(i).Append(",\"name\":\"item ø ").Append(i).Append("\",\"tags\":[\"a\",\"b\"]}");
        sb.Append(']');

        var watch = Stopwatch.StartNew();
        var pretty = JsonTool.Format(sb.ToString(), false);
        var min = JsonTool.Format(pretty.Text, true);
        watch.Stop();

        pretty.Ok.ShouldBeTrue();
        min.Text.ShouldBe(sb.ToString());
        watch.Elapsed.ShouldBeLessThan(TimeSpan.FromSeconds(1));
    }

    [Fact]
    public void Deep_nesting_beyond_the_limit_is_an_error_not_a_crash()
    {
        var json = new string('[', 5000) + new string(']', 5000);

        JsonTool.Format(json, false).Ok.ShouldBeFalse();
    }
}

public class TimestampToolTests
{
    private static readonly TimeZoneInfo Plus2 =
        TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

    private static string Value(IReadOnlyList<Labeled> rows, string label) => rows.Single(r => r.Label == label).Value;

    [Fact]
    public void Seconds_show_utc_and_local()
    {
        TimestampTool.TryFromUnix(1700000000, Plus2, out var rows).ShouldBeTrue();

        Value(rows, "UTC").ShouldBe("2023-11-14T22:13:20Z");
        Value(rows, "Local").ShouldBe("2023-11-15 00:13:20 +02:00");
    }

    [Fact]
    public void Milliseconds_are_recognised_above_1e11()
    {
        TimestampTool.TryFromUnix(1700000000123, Plus2, out var rows).ShouldBeTrue();

        Value(rows, "UTC").ShouldBe("2023-11-14T22:13:20.123Z");
        Value(rows, "Local").ShouldBe("2023-11-15 00:13:20.123 +02:00");
    }

    [Fact]
    public void The_limit_itself_is_still_seconds()
    {
        TimestampTool.TryFromUnix(100_000_000_000, TimeZoneInfo.Utc, out var rows).ShouldBeTrue();

        Value(rows, "UTC").ShouldBe("5138-11-16T09:46:40Z");
    }

    [Fact]
    public void Negative_seconds_are_before_1970()
    {
        TimestampTool.TryFromUnix(-1, TimeZoneInfo.Utc, out var rows).ShouldBeTrue();

        Value(rows, "UTC").ShouldBe("1969-12-31T23:59:59Z");
    }

    [Fact]
    public void A_number_outside_the_calendar_is_refused()
    {
        TimestampTool.TryFromUnix(long.MaxValue, TimeZoneInfo.Utc, out _).ShouldBeFalse();
        TimestampTool.TryFromUnix(long.MinValue, TimeZoneInfo.Utc, out _).ShouldBeFalse();
        TimestampTool.TryFromUnix(999_999_999_999_999, TimeZoneInfo.Utc, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData("2023-11-14T22:13:20Z", "1700000000", "1700000000000")]
    [InlineData("2023-11-15T00:13:20+02:00", "1700000000", "1700000000000")]
    [InlineData("2023-11-14", "1699920000", "1699920000000")]
    [InlineData("2023-11-14 22:13:20", "1700000000", "1700000000000")]
    [InlineData("2023-11-14T22:13:20.123Z", "1700000000", "1700000000123")]
    public void An_iso_date_gives_unix_time(string text, string seconds, string millis)
    {
        TimestampTool.TryFromDate(text, out var rows).ShouldBeTrue();

        Value(rows, "Unix seconds").ShouldBe(seconds);
        Value(rows, "Unix milliseconds").ShouldBe(millis);
    }

    [Theory]
    [InlineData("tomorrow")]
    [InlineData("")]
    [InlineData("2023-13-45")]
    public void Not_a_date_is_refused(string text) => TimestampTool.TryFromDate(text, out _).ShouldBeFalse();

    [Fact]
    public void Now_gives_seconds_milliseconds_and_utc()
    {
        var rows = TimestampTool.Now(new DateTimeOffset(2023, 11, 14, 22, 13, 20, 123, TimeSpan.Zero), Plus2);

        Value(rows, "Unix seconds").ShouldBe("1700000000");
        Value(rows, "Unix milliseconds").ShouldBe("1700000000123");
        Value(rows, "UTC").ShouldBe("2023-11-14T22:13:20.123Z");
    }
}

public class ColorToolTests
{
    private static string Value(IReadOnlyList<Labeled> rows, string label) => rows.Single(r => r.Label == label).Value;

    [Theory]
    [InlineData("#ff8800")]
    [InlineData("#FF8800")]
    [InlineData("#f80")]
    [InlineData("rgb(255,136,0)")]
    [InlineData("rgb(255, 136, 0)")]
    [InlineData("RGB(255 136 0)")]
    [InlineData("hsl(32,100%,50%)")]
    [InlineData("hsl(32, 100%, 50%)")]
    public void The_same_orange_in_every_form(string text)
    {
        ColorTool.TryParse(text, out var color).ShouldBeTrue();

        var rows = ColorTool.Format(color);
        Value(rows, "Hex").ShouldBe("#ff8800");
        Value(rows, "RGB").ShouldBe("rgb(255, 136, 0)");
        Value(rows, "HSL").ShouldBe("hsl(32, 100%, 50%)");
    }

    [Theory]
    [InlineData("#ff880080")]
    [InlineData("#f808")]
    [InlineData("rgba(255,136,0,0.5)")]
    [InlineData("hsla(32,100%,50%,0.5)")]
    public void Alpha_is_kept(string text)
    {
        ColorTool.TryParse(text, out var color).ShouldBeTrue();

        color.A.ShouldBeInRange(127, 136); // #f808 is 0x88
        var rows = ColorTool.Format(color);
        Value(rows, "Hex").ShouldStartWith("#ff8800");
        Value(rows, "Hex").Length.ShouldBe(9);
        Value(rows, "RGB").ShouldStartWith("rgba(255, 136, 0, ");
        Value(rows, "HSL").ShouldStartWith("hsla(32, 100%, 50%, ");
    }

    [Fact]
    public void Exact_alpha_text()
    {
        ColorTool.TryParse("#ff880080", out var color).ShouldBeTrue();
        var rows = ColorTool.Format(color);

        Value(rows, "Hex").ShouldBe("#ff880080");
        Value(rows, "RGB").ShouldBe("rgba(255, 136, 0, 0.5)");
        Value(rows, "HSL").ShouldBe("hsla(32, 100%, 50%, 0.5)");
    }

    [Fact]
    public void Greys_have_no_hue_or_saturation()
    {
        ColorTool.TryParse("#000", out var black).ShouldBeTrue();
        Value(ColorTool.Format(black), "HSL").ShouldBe("hsl(0, 0%, 0%)");
        ColorTool.TryParse("#ffffff", out var white).ShouldBeTrue();
        Value(ColorTool.Format(white), "HSL").ShouldBe("hsl(0, 0%, 100%)");
        ColorTool.TryParse("#808080", out var grey).ShouldBeTrue();
        Value(ColorTool.Format(grey), "HSL").ShouldBe("hsl(0, 0%, 50%)");
    }

    [Fact]
    public void Primary_colours()
    {
        ColorTool.TryParse("hsl(120,100%,50%)", out var green).ShouldBeTrue();
        Value(ColorTool.Format(green), "Hex").ShouldBe("#00ff00");
        ColorTool.TryParse("hsl(-120,100%,50%)", out var blue).ShouldBeTrue();
        Value(ColorTool.Format(blue), "Hex").ShouldBe("#0000ff");
        ColorTool.TryParse("hsl(480,100%,50%)", out var green2).ShouldBeTrue();
        Value(ColorTool.Format(green2), "Hex").ShouldBe("#00ff00");
    }

    [Theory]
    [InlineData("")]
    [InlineData("#")]
    [InlineData("#12")]
    [InlineData("#12345")]
    [InlineData("#ggg")]
    [InlineData("rgb(256,0,0)")]
    [InlineData("rgb(1,2)")]
    [InlineData("rgb(a,b,c)")]
    [InlineData("hsl(10,101%,50%)")]
    [InlineData("rgb(1,2,3")]
    [InlineData("red")]
    public void Invalid_colours_are_refused(string text) => ColorTool.TryParse(text, out _).ShouldBeFalse();
}

public class JsonErrorTests
{
    [Fact]
    public void A_lone_surrogate_escape_is_invalid_not_an_exception()
    {
        var result = JsonTool.Format("{\"a\":\"\\ud800\"}", false);

        result.Ok.ShouldBeFalse();
    }

    [Fact]
    public void The_column_counts_characters_not_bytes()
    {
        var ascii = JsonTool.Format("{\"abc\": }", false);
        var wide = JsonTool.Format("{\"é😀\": }", false); // the same length in UTF-16 characters, 3 more bytes

        ascii.Ok.ShouldBeFalse();
        wide.Line.ShouldBe(ascii.Line);
        wide.Column.ShouldBe(ascii.Column);
    }

    [Fact]
    public void The_column_is_one_based_and_points_at_the_problem()
    {
        var result = JsonTool.Format("[1,\n  x]", false);

        result.Line.ShouldBe(2);
        result.Column.ShouldBe(3);
    }
}

public class JsonUnicodeTests
{
    private const string Source = "{\"b\":1.50,\"a\":[1,2],\"ø\":\"🔥 𠀋 ø\\n\\\"q\\\"\\u0001\"}";

    [Fact]
    public void Formatting_keeps_characters_outside_the_bmp_as_themselves()
    {
        var text = JsonTool.Format(Source, false).Text;

        text.ShouldContain("\"ø\": \"🔥 𠀋 ø\\n\\\"q\\\"\\u0001\"");
        text.ShouldNotContain("\\uD8");
        text.ShouldContain("1.50");
    }

    [Fact]
    public void Minifying_keeps_characters_outside_the_bmp_as_themselves()
    {
        JsonTool.Format(Source, true).Text.ShouldBe(Source);
    }
}
