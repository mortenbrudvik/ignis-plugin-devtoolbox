using System.Reflection;
using System.Text;
using System.Text.Json;
using Ignis.Plugins.Sdk;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Ignis.Plugin.DevToolbox.Tests;

public class WireSizeTests
{
    [Theory]
    [InlineData("abc", 3)]
    [InlineData("é", 6)]
    [InlineData("日", 6)]
    [InlineData("\"", 6)]
    [InlineData("\\", 2)]
    [InlineData("\n", 2)]
    [InlineData("\u0001", 6)]
    [InlineData("😀", 12)]
    public void Counts_what_the_sdks_encoder_writes(string text, int bytes) => WireSize.Of(text).ShouldBe(bytes);

    [Fact]
    public void Never_underestimates_the_real_encoding()
    {
        var rng = new Random(7);
        string[] pieces = ["a", "Z", " ", "9", "\"", "\\", "/", "<", ">", "&", "'", "+", "`", "\r", "\n", "\t", "\b", "\f",
            "\u0000", "\u001f", "\u007f", "é", "日", "😀", "\u2028"];
        for (var i = 0; i < 200; i++)
        {
            var text = string.Concat(Enumerable.Range(0, rng.Next(1, 60)).Select(_ => pieces[rng.Next(pieces.Length)]));
            var real = Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text)) - 2;
            WireSize.Of(text).ShouldBeGreaterThanOrEqualTo(real, text);
        }
    }
}

public class LimitsTests
{
    private static readonly TimeZoneInfo Utc = TimeZoneInfo.Utc;
    private readonly FakeHost _host = new();
    private readonly Lines _log = new();

    private DevToolboxPlugin Plugin() =>
        new(_host, Guid.NewGuid, new FakeTimeProvider(new DateTimeOffset(2023, 11, 14, 0, 0, 0, TimeSpan.Zero)), Utc, _log);

    private static async Task<List<PluginResult>> Query(DevToolboxPlugin plugin, string text)
    {
        var rows = new List<PluginResult>();
        await foreach (var row in plugin.QueryAsync(new PluginQuery(text, "dev", "keyword"), CancellationToken.None))
            rows.Add(row);
        return rows;
    }

    private static string? Internal(PluginAction action, string name) =>
        (string?)typeof(PluginAction).GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(action);

    private static int Json(string? text) => text is null ? 0 : Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(text));

    /// <summary>What the row costs on the wire, as the SDK's encoder writes the strings (Ignis drops a result over 1 MB).</summary>
    private static int RowBytes(PluginResult row) =>
        Json(row.Id) + Json(row.Title) + Json(row.Subtitle) + Json(row.PreviewText) + Json(row.Autocomplete)
        + row.Actions.Sum(a => Json(Internal(a, "Text")) + Json(Internal(a, "Title")) + 200);

    private static bool IsOwnCopy(PluginResult row) => row.Actions[0] is { } a && Internal(a, "Kind") is null && Internal(a, "Id") == "copy";

    private static string JsonOf(string value) => "{\"t\":\"" + value + "\"}";

    [Fact]
    public async Task Non_ascii_json_is_copied_by_the_plugin_and_the_row_fits_in_one_page()
    {
        _host.Clipboard = JsonOf(new string('日', 180_000)); // 180k characters, 1.08 MB as \uXXXX

        var row = (await Query(Plugin(), "json min")).ShouldHaveSingleItem();

        IsOwnCopy(row).ShouldBeTrue();
        RowBytes(row).ShouldBeLessThan(1_000_000);
    }

    [Fact]
    public async Task Quote_dense_json_is_copied_by_the_plugin_and_the_row_fits_in_one_page()
    {
        _host.Clipboard = JsonOf(string.Concat(Enumerable.Repeat("\\\"", 90_000))); // 180k characters, 8 bytes each when encoded

        var row = (await Query(Plugin(), "json min")).ShouldHaveSingleItem();

        IsOwnCopy(row).ShouldBeTrue();
        RowBytes(row).ShouldBeLessThan(1_000_000);
    }

    [Fact]
    public async Task Ascii_json_that_fits_keeps_the_built_in_copy_even_above_200k_characters()
    {
        _host.Clipboard = JsonOf(new string('x', 250_000));

        var row = (await Query(Plugin(), "json min")).ShouldHaveSingleItem();

        IsOwnCopy(row).ShouldBeFalse();
        Internal(row.Actions[0], "Kind").ShouldBe("copy");
        RowBytes(row).ShouldBeLessThan(1_000_000);
    }

    [Fact]
    public async Task A_value_too_large_for_the_host_is_shown_as_such_and_logged()
    {
        var json = JsonOf(new string('日', 900_000)); // 5.4 MB encoded: over the host's 4 MB message
        _host.Clipboard = json;

        var row = (await Query(Plugin(), "json min")).ShouldHaveSingleItem();

        row.Title.ShouldBe($"Too large to copy: {json.Length:N0} characters");
        row.Actions.ShouldBeEmpty();
        row.PreviewText.ShouldBeNull();
        _log.All.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Json_with_a_lone_surrogate_escape_is_invalid_not_a_crash()
    {
        _host.Clipboard = "{\"a\":\"\\ud800\"}";

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldStartWith("Invalid JSON");
        row.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_clipboard_over_the_hosts_limit_says_too_large_not_permission()
    {
        _host.ReadFails = new PluginHostException(-32002, "The clipboard text is too large.");

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldBe("The clipboard text is too large.");
        (row.Title + row.Subtitle).ShouldNotContain("permission");
        _log.All.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Remembered_values_are_capped_by_total_size_and_the_oldest_go_first()
    {
        _host.Clipboard = JsonOf(new string('x', 700_000));
        var plugin = Plugin();
        var rows = new List<PluginResult>();
        for (var i = 0; i < 40; i++) // 40 x 1.4 MB as .NET strings is over the 32 MB cap
            rows.Add((await Query(plugin, "json min")).Single());

        await plugin.InvokeAsync(new PluginActionRequest(rows[0].Id, "paste"), CancellationToken.None);
        await plugin.InvokeAsync(new PluginActionRequest(rows[^1].Id, "paste"), CancellationToken.None);

        _host.Pasted.ShouldHaveSingleItem().ShouldBe(_host.Clipboard);
    }

    [Fact]
    public async Task Control_characters_show_as_symbols_in_the_title_only()
    {
        var value = "a\u0000b\u001fc\u007fd";
        var row = (await Query(Plugin(), "unb64 " + Base64Codec.Encode(value))).ShouldHaveSingleItem();

        row.Title.ShouldBe("a\u2400b\u241fc\u2421d");
        Internal(row.Actions[0], "Text").ShouldBe(value);
        row.PreviewText.ShouldBe(value);
    }
}
