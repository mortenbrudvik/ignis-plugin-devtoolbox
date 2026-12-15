using Ignis.Plugins.Sdk;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace Ignis.Plugin.DevToolbox.Tests;

internal sealed class FakeHost : IHostCalls
{
    public string? Clipboard { get; set; }
    public bool ReadThrows { get; set; }
    public Exception? ReadFails { get; set; }
    public bool PasteThrows { get; set; }
    public List<string> Pasted { get; } = [];
    public List<string> ClipboardWrites { get; } = [];
    public int Reads { get; private set; }

    public Task<string?> GetClipboardTextAsync(CancellationToken ct)
    {
        Reads++;
        if (ReadFails != null)
            return Task.FromException<string?>(ReadFails);
        return ReadThrows ? Task.FromException<string?>(new InvalidOperationException("denied")) : Task.FromResult(Clipboard);
    }

    public Task SetClipboardTextAsync(string text, CancellationToken ct)
    {
        ClipboardWrites.Add(text);
        return Task.CompletedTask;
    }

    public Task PasteAsync(string text, CancellationToken ct)
    {
        if (PasteThrows)
            return Task.FromException(new InvalidOperationException("nothing to paste into"));
        Pasted.Add(text);
        return Task.CompletedTask;
    }
}

internal sealed class Lines : IPluginLogger
{
    public List<string> All { get; } = [];
    public void Debug(string message) => All.Add(message);
    public void Info(string message) => All.Add(message);
    public void Warn(string message, Exception? exception = null) => All.Add(message);
    public void Error(string message, Exception? exception = null) => All.Add(message);
}

public class PluginTests
{
    private static readonly Guid Fixed = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly TimeZoneInfo Plus2 = TimeZoneInfo.CreateCustomTimeZone("plus2", TimeSpan.FromHours(2), "plus2", "plus2");

    private readonly FakeHost _host = new();
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2023, 11, 14, 22, 13, 20, 123, TimeSpan.Zero));
    private readonly Lines _log = new();
    private int _guids;

    private DevToolboxPlugin Plugin() =>
        new(_host, () => _guids++ == 0 ? Fixed : Guid.NewGuid(), _time, Plus2, _log);

    private static async Task<List<PluginResult>> Query(DevToolboxPlugin plugin, string text)
    {
        var rows = new List<PluginResult>();
        await foreach (var row in plugin.QueryAsync(new PluginQuery(text, "dev", "keyword"), CancellationToken.None))
            rows.Add(row);
        return rows;
    }

    /// <summary>What an action is (its kind, id and text are internal to the SDK, so they are read by reflection).</summary>
    private sealed record ActionView(string? Kind, string Id, string Title, string? Text, bool IsDefault, string? Shortcut, bool HideAtOnce);

    private static string? Internal(PluginAction action, string name) =>
        (string?)typeof(PluginAction).GetProperty(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
            .GetValue(action);

    private static IReadOnlyList<ActionView> Dtos(PluginResult row) => row.Actions
        .Select(a => new ActionView(Internal(a, "Kind"), Internal(a, "Id")!, Internal(a, "Title")!, Internal(a, "Text"),
            a.IsDefault, a.Shortcut, a.HideAtOnce))
        .ToList();

    [Fact]
    public async Task Dev_alone_lists_the_commands_and_enter_types_the_command()
    {
        var rows = await Query(Plugin(), "");

        rows.Select(r => r.Title).ShouldBe(
            ["guid", "hash", "sha256", "sha1", "md5", "sha512", "b64", "unb64", "url", "unurl", "json", "ts", "#ff8800"]);
        var guid = Dtos(rows[0]).ShouldHaveSingleItem();
        guid.Kind.ShouldBe("setQuery");
        guid.Text.ShouldBe("dev guid ");
        rows[0].Autocomplete.ShouldBe("guid ");
        Dtos(rows[^1]).ShouldHaveSingleItem().Text.ShouldBe("dev #");
        rows.ShouldAllBe(r => r.Subtitle != null);
    }

    [Fact]
    public async Task A_prefix_of_commands_lists_the_matching_ones()
    {
        var rows = await Query(Plugin(), "sh");

        rows.Select(r => r.Title).ShouldBe(["sha256", "sha1", "sha512"]);
    }

    [Fact]
    public async Task Guid_gives_three_forms_and_a_new_one_each_time()
    {
        var plugin = Plugin();
        var first = await Query(plugin, "guid");
        var second = await Query(plugin, "guid");

        first.Select(r => r.Title).ShouldBe(
            ["0f8fad5b-d9cb-469f-a165-70867728950e", "0F8FAD5B-D9CB-469F-A165-70867728950E", "0f8fad5bd9cb469fa16570867728950e"]);
        second[0].Title.ShouldNotBe(first[0].Title);
        second[0].Id.ShouldNotBe(first[0].Id);
    }

    [Fact]
    public async Task Every_value_row_copies_on_enter_and_pastes_on_a_shortcut()
    {
        var rows = await Query(Plugin(), "sha256 abc");

        var row = rows.ShouldHaveSingleItem();
        row.Title.ShouldBe("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad");
        row.Subtitle.ShouldBe("SHA-256");
        var actions = Dtos(row);
        actions.Count.ShouldBe(2);
        actions[0].Kind.ShouldBe("copy");
        actions[0].Text.ShouldBe(row.Title);
        actions[0].IsDefault.ShouldBeTrue();
        actions[1].Id.ShouldBe("paste");
        actions[1].Title.ShouldBe("Paste");
        actions[1].Shortcut.ShouldBe("Alt+V");
        actions[1].HideAtOnce.ShouldBeTrue();
        actions[1].IsDefault.ShouldBeFalse();
    }

    [Fact]
    public async Task The_paste_shortcut_has_Alt_and_is_none_of_ignis_own_keys()
    {
        var rows = await Query(Plugin(), "md5 abc");

        var shortcut = Dtos(rows[0])[1].Shortcut!;
        shortcut.ShouldContain("Alt");
        new[] { "Ctrl+V", "Ctrl+C", "Ctrl+A", "Ctrl+X", "Ctrl+Z", "Ctrl+Y", "Ctrl+Shift+C", "Ctrl+Shift+E", "Ctrl+Shift+R", "Alt+F4", "Alt+Space", "F10", "Shift+F10" }.ShouldNotContain(shortcut);
    }

    [Fact]
    public async Task Hash_gives_a_row_per_algorithm()
    {
        var rows = await Query(Plugin(), "hash abc");

        rows.Select(r => r.Subtitle).ShouldBe(["SHA-256", "SHA-1", "MD5", "SHA-512"]);
        rows[2].Title.ShouldBe("900150983cd24fb0d6963f7d28e17f72");
        rows.Select(r => r.Id).Distinct().Count().ShouldBe(4);
    }

    [Fact]
    public async Task The_text_is_what_follows_one_space_exactly()
    {
        var rows = await Query(Plugin(), "b64  hi ");

        rows.ShouldHaveSingleItem().Title.ShouldBe(Base64Codec.Encode(" hi "));
    }

    [Fact]
    public async Task The_command_is_case_insensitive()
    {
        var rows = await Query(Plugin(), "MD5 abc");

        rows.ShouldHaveSingleItem().Title.ShouldBe("900150983cd24fb0d6963f7d28e17f72");
    }

    [Fact]
    public async Task Unb64_decodes_and_invalid_input_does_nothing()
    {
        var plugin = Plugin();

        (await Query(plugin, "unb64 SGVsbG8")).ShouldHaveSingleItem().Title.ShouldBe("Hello");

        var bad = (await Query(plugin, "unb64 !!!")).ShouldHaveSingleItem();
        bad.Title.ShouldBe("Not valid Base64");
        bad.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Url_encodes_and_decodes()
    {
        var plugin = Plugin();

        (await Query(plugin, "url a b&c")).ShouldHaveSingleItem().Title.ShouldBe("a%20b%26c");
        (await Query(plugin, "unurl a%20b%26c")).ShouldHaveSingleItem().Title.ShouldBe("a b&c");
    }

    [Theory]
    [InlineData("b64")]
    [InlineData("unb64")]
    [InlineData("url")]
    [InlineData("unurl")]
    [InlineData("hash")]
    [InlineData("sha1")]
    public async Task A_command_that_needs_text_hints_when_there_is_none(string command)
    {
        var rows = await Query(Plugin(), command);

        var row = rows.ShouldHaveSingleItem();
        row.Title.ShouldBe($"Type some text after 'dev {command}'");
        row.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task An_unknown_command_gives_only_a_hint()
    {
        var rows = await Query(Plugin(), "frobnicate now");

        var row = rows.ShouldHaveSingleItem();
        row.Title.ShouldBe("Unknown command. Type 'dev' to see them all.");
        row.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Json_formats_the_clipboard_without_changing_it()
    {
        _host.Clipboard = "{\"b\":1,\"a\":[1,2]}";

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldBe("Formatted JSON · 7 lines");
        row.PreviewText.ShouldBe("{\n  \"b\": 1,\n  \"a\": [\n    1,\n    2\n  ]\n}");
        Dtos(row)[0].Text.ShouldBe(row.PreviewText);
        _host.ClipboardWrites.ShouldBeEmpty();
    }

    [Fact]
    public async Task Json_min_minifies()
    {
        _host.Clipboard = "{ \"b\": 1,\n \"a\": [1, 2] }";

        var row = (await Query(Plugin(), "json min")).ShouldHaveSingleItem();

        row.Title.ShouldBe("Minified JSON · 17 characters");
        Dtos(row)[0].Text.ShouldBe("{\"b\":1,\"a\":[1,2]}");
    }

    [Fact]
    public async Task Invalid_json_names_the_position_and_does_nothing()
    {
        _host.Clipboard = "{\n  \"a\": }";

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldStartWith("Invalid JSON at line 2, column ");
        row.Actions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \n ")]
    public async Task An_empty_clipboard_says_so(string? clipboard)
    {
        _host.Clipboard = clipboard;

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldBe("The clipboard has no text");
        row.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_clipboard_that_cannot_be_read_says_so()
    {
        _host.ReadThrows = true;

        var row = (await Query(Plugin(), "json")).ShouldHaveSingleItem();

        row.Title.ShouldBe("The clipboard could not be read");
        _log.All.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Json_with_another_word_hints_and_does_not_read_the_clipboard()
    {
        var row = (await Query(Plugin(), "json pretty")).ShouldHaveSingleItem();

        row.Title.ShouldBe("Type 'dev json' or 'dev json min'");
        _host.Reads.ShouldBe(0);
    }

    [Fact]
    public async Task Other_commands_never_read_the_clipboard()
    {
        var plugin = Plugin();
        foreach (var text in new[] { "", "guid", "sha256 x", "b64 x", "ts", "#fff" })
            await Query(plugin, text);

        _host.Reads.ShouldBe(0);
    }

    [Fact]
    public async Task A_big_json_is_copied_by_the_plugin_and_its_preview_is_cut()
    {
        _host.Clipboard = "[" + string.Join(",", Enumerable.Range(0, 60_000).Select(i => "{\"id\":" + i + "}")) + "]";
        var plugin = Plugin();

        var rows = await Query(plugin, "json");

        var row = rows.ShouldHaveSingleItem();
        var actions = Dtos(row);
        actions[0].Kind.ShouldBeNull(); // a custom action, not the built-in copy (a result over 1 MB is dropped by Ignis)
        actions[0].Id.ShouldBe("copy");
        row.PreviewText!.Length.ShouldBeLessThan(120_000);
        (await plugin.InvokeAsync(new PluginActionRequest(row.Id, "copy"), CancellationToken.None)).ShouldBe(ActionOutcome.Hide);
        _host.ClipboardWrites.ShouldHaveSingleItem().Length.ShouldBeGreaterThan(BigLimit);
    }

    private const int BigLimit = 200_000;

    [Fact]
    public async Task The_big_copy_puts_the_whole_value_on_the_clipboard()
    {
        _host.Clipboard = "[" + string.Join(",", Enumerable.Range(0, 60_000).Select(i => "{\"id\":" + i + "}")) + "]";
        var plugin = Plugin();
        var row = (await Query(plugin, "json min")).ShouldHaveSingleItem();

        var outcome = await plugin.InvokeAsync(new PluginActionRequest(row.Id, "copy"), CancellationToken.None);

        outcome.ShouldBe(ActionOutcome.Hide);
        _host.ClipboardWrites.ShouldHaveSingleItem().ShouldBe(_host.Clipboard);
    }

    [Fact]
    public async Task Ts_alone_is_now()
    {
        var rows = await Query(Plugin(), "ts");

        rows.Select(r => (r.Subtitle, r.Title)).ShouldBe(
        [
            ("Unix seconds", "1700000000"),
            ("Unix milliseconds", "1700000000123"),
            ("UTC", "2023-11-14T22:13:20.123Z"),
            ("Local", "2023-11-15 00:13:20.123 +02:00"),
        ]);
    }

    [Fact]
    public async Task Ts_with_a_number_or_a_date()
    {
        var plugin = Plugin();

        var fromNumber = await Query(plugin, "ts 1700000000");
        fromNumber.Select(r => r.Title).ShouldBe(["2023-11-14T22:13:20Z", "2023-11-15 00:13:20 +02:00"]);

        var fromDate = await Query(plugin, "ts 2023-11-14T22:13:20Z");
        fromDate.Select(r => r.Title).ShouldBe(["1700000000", "1700000000000"]);

        var bad = (await Query(plugin, "ts tomorrow")).ShouldHaveSingleItem();
        bad.Title.ShouldBe("Not a number or a date");
        bad.Actions.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("#ff8800")]
    [InlineData("rgb(255,136,0)")]
    [InlineData("hsl(32,100%,50%)")]
    [InlineData("  RGB(255, 136, 0)  ")]
    public async Task A_colour_gives_hex_rgb_and_hsl(string text)
    {
        var rows = await Query(Plugin(), text);

        rows.Select(r => r.Title).ShouldBe(["#ff8800", "rgb(255, 136, 0)", "hsl(32, 100%, 50%)"]);
        rows.Select(r => r.Subtitle).ShouldBe(["Hex", "RGB", "HSL"]);
    }

    [Fact]
    public async Task A_bad_colour_hints()
    {
        var row = (await Query(Plugin(), "#12")).ShouldHaveSingleItem();

        row.Title.ShouldBe("Not a colour");
        row.Actions.ShouldBeEmpty();
    }

    [Fact]
    public async Task Paste_pastes_the_value_and_leaves_the_clipboard_alone()
    {
        var plugin = Plugin();
        var rows = await Query(plugin, "sha1 abc");

        var outcome = await plugin.InvokeAsync(new PluginActionRequest(rows[0].Id, "paste"), CancellationToken.None);

        outcome.ShouldBe(ActionOutcome.Hide);
        _host.Pasted.ShouldBe(["a9993e364706816aba3e25717850c26c9cd0d89d"]);
        _host.ClipboardWrites.ShouldBeEmpty();
    }

    [Fact]
    public async Task Paste_finds_the_right_row_even_after_newer_searches()
    {
        var plugin = Plugin();
        var old = await Query(plugin, "md5 abc");
        await Query(plugin, "md5 abcd");

        await plugin.InvokeAsync(new PluginActionRequest(old[0].Id, "paste"), CancellationToken.None);

        _host.Pasted.ShouldBe(["900150983cd24fb0d6963f7d28e17f72"]);
    }

    [Fact]
    public async Task Paste_that_fails_is_logged_and_does_not_throw()
    {
        _host.PasteThrows = true;
        var plugin = Plugin();
        var rows = await Query(plugin, "md5 abc");

        var outcome = await plugin.InvokeAsync(new PluginActionRequest(rows[0].Id, "paste"), CancellationToken.None);

        outcome.ShouldBe(ActionOutcome.Hide);
        _log.All.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task An_unknown_row_or_action_does_nothing()
    {
        var plugin = Plugin();

        (await plugin.InvokeAsync(new PluginActionRequest("nope", "paste"), CancellationToken.None)).ShouldBe(ActionOutcome.Hide);
        (await plugin.InvokeAsync(new PluginActionRequest(null, "paste"), CancellationToken.None)).ShouldBe(ActionOutcome.Hide);
        (await plugin.InvokeAsync(new PluginActionRequest("x", "bogus"), CancellationToken.None)).ShouldBe(ActionOutcome.Hide);
        _host.Pasted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Old_rows_are_forgotten_so_memory_stays_bounded()
    {
        var plugin = Plugin();
        var first = await Query(plugin, "md5 first");
        for (var i = 0; i < 100; i++)
            await Query(plugin, "md5 x" + i);

        await plugin.InvokeAsync(new PluginActionRequest(first[0].Id, "paste"), CancellationToken.None);

        _host.Pasted.ShouldBeEmpty();
    }

    [Fact]
    public async Task Multi_line_values_are_one_line_in_the_title_and_whole_in_the_preview()
    {
        var plugin = Plugin();
        var text = Base64Codec.Encode("line one\r\nline two");

        var row = (await Query(plugin, "unb64 " + text)).ShouldHaveSingleItem();

        row.Title.ShouldBe("line one line two");
        row.PreviewText.ShouldBe("line one\r\nline two");
        Dtos(row)[0].Text.ShouldBe("line one\r\nline two");
    }

    [Fact]
    public async Task Unicode_survives_the_trip()
    {
        var row = (await Query(Plugin(), "b64 ø😀")).ShouldHaveSingleItem();

        row.Title.ShouldBe(Base64Codec.Encode("ø😀"));
    }
}

public class ManifestTests
{
    [Fact]
    public void The_plugin_json_is_the_designs_manifest()
    {
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(FindPluginJson()));
        var root = doc.RootElement;

        root.GetProperty("id").GetString().ShouldBe("ignis.devtoolbox");
        root.GetProperty("name").GetString().ShouldBe("Dev Toolbox");
        root.GetProperty("keyword").GetString().ShouldBe("dev");
        root.GetProperty("protocolVersion").GetInt32().ShouldBe(1);
        root.GetProperty("minIgnisVersion").GetString().ShouldBe("2.2.0");
        root.GetProperty("version").GetString().ShouldBe("1.0.1");
        root.GetProperty("author").GetString().ShouldBe("Morten Brudvik");
        root.GetProperty("description").GetString().ShouldBe(
            "Developer helpers: GUIDs, hashes, Base64, URL encoding, JSON, timestamps and colours. Type 'dev'.");
        root.GetProperty("permissions").EnumerateArray().Select(p => p.GetString()).ShouldBe(["clipboard", "paste"]);
        root.TryGetProperty("items", out _).ShouldBeFalse();
    }

    private static string FindPluginJson()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "plugin.json");
            if (File.Exists(candidate))
                return candidate;
        }

        throw new FileNotFoundException("plugin.json");
    }
}
