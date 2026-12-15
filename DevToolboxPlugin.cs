using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using Ignis.Plugins.Sdk;

namespace Ignis.Plugin.DevToolbox;

/// <summary>What the plugin asks Ignis to do; a seam so the tests never touch the real clipboard or a window.</summary>
internal interface IHostCalls
{
    Task<string?> GetClipboardTextAsync(CancellationToken ct);

    Task SetClipboardTextAsync(string text, CancellationToken ct);

    Task PasteAsync(string text, CancellationToken ct);
}

/// <summary>The real calls: the SDK's host services.</summary>
internal sealed class SdkHostCalls(PluginHostServices host) : IHostCalls
{
    public Task<string?> GetClipboardTextAsync(CancellationToken ct) => host.GetClipboardTextAsync(ct);

    public Task SetClipboardTextAsync(string text, CancellationToken ct) => host.SetClipboardTextAsync(text, ct);

    public Task PasteAsync(string text, CancellationToken ct) => host.PasteAsync(text, ct);
}

/// <summary>
/// Developer helpers: the first word after the keyword picks the command, the rest (after one space, as typed) is its
/// input. Every answer row copies on Enter and can paste on Alt+V.
/// </summary>
internal sealed class DevToolboxPlugin : IQueryHandler, IActionHandler, IPluginStartup
{
    /// <summary>
    /// Past this many encoded bytes in one result the copy is done by the plugin: Ignis drops a result over 1 MB (the SDK's
    /// page size) without a word, and the built-in copy carries the whole value in the result.
    /// </summary>
    internal const int BuiltInRowLimit = 600_000;

    /// <summary>The host's clipboard and paste calls are one message of at most 4 MB; past this a value is not tried.</summary>
    internal const int HostMessageLimit = 3_500_000;

    /// <summary>All remembered values together, as .NET strings (two bytes a character).</summary>
    internal const long RememberedBytes = 32L * 1024 * 1024;

    internal const int PreviewLimit = 50_000;

    private const int TitleLimit = 200;
    private const int RememberedValues = 64;
    private const string Keyword = "dev";

    private static readonly (string Name, string Hint)[] Commands =
    [
        ("guid", "New GUIDs: lower case, upper case, no dashes"),
        ("hash", "Every hash of some text"),
        ("sha256", "SHA-256 of some text"),
        ("sha1", "SHA-1 of some text"),
        ("md5", "MD5 of some text"),
        ("sha512", "SHA-512 of some text"),
        ("b64", "Base64 of some text"),
        ("unb64", "Text from Base64"),
        ("url", "Percent-encode some text"),
        ("unurl", "Decode percent-encoded text"),
        ("json", "Format the JSON on the clipboard; add min to minify"),
        ("ts", "Unix time: a number, a date, or now"),
    ];

    private readonly Func<Guid> _newGuid;
    private readonly TimeProvider _time;
    private readonly TimeZoneInfo _zone;
    private readonly object _gate = new();
    private readonly Dictionary<string, string> _values = [];
    private readonly Queue<string> _order = new();
    private long _remembered;
    private IHostCalls? _host;
    private IPluginLogger? _log;
    private int _queries;

    public DevToolboxPlugin()
        : this(null, Guid.NewGuid, TimeProvider.System, TimeZoneInfo.Local, null)
    {
    }

    public DevToolboxPlugin(IHostCalls? host, Func<Guid> newGuid, TimeProvider time, TimeZoneInfo zone, IPluginLogger? log)
    {
        _host = host;
        _newGuid = newGuid;
        _time = time;
        _zone = zone;
        _log = log;
    }

    public Task StartAsync(PluginContext context, CancellationToken ct)
    {
        _host ??= new SdkHostCalls(context.Host);
        _log ??= context.Logger;
        return Task.CompletedTask;
    }

    public async IAsyncEnumerable<PluginResult> QueryAsync(PluginQuery query, [EnumeratorCancellation] CancellationToken ct)
    {
        var rows = await BuildAsync(query.Text ?? "", ct).ConfigureAwait(false);
        var n = Interlocked.Increment(ref _queries);
        foreach (var row in rows)
            yield return ToResult(row, $"{n}.{row.Key}");
    }

    public async Task<ActionOutcome> InvokeAsync(PluginActionRequest request, CancellationToken ct)
    {
        string? value = null;
        if (request.ResultId is { } id)
        {
            lock (_gate)
                _values.TryGetValue(id, out value);
        }

        if (value is null || _host is null)
            return ActionOutcome.Hide;

        try
        {
            switch (request.ActionId)
            {
                case "paste":
                    // Ignis puts the text on the clipboard for the paste and puts the old content back; nothing more here.
                    await _host.PasteAsync(value, ct).ConfigureAwait(false);
                    break;
                case "copy":
                    await _host.SetClipboardTextAsync(value, ct).ConfigureAwait(false);
                    break;
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Nothing to paste into, or Ignis refused. Ignis is hidden already, so nothing is thrown at it.
            _log?.Warn($"The '{request.ActionId}' action failed: {e.Message}");
        }

        return ActionOutcome.Hide;
    }

    private sealed record Row(string Key, string Title, string? Subtitle = null, string? Value = null, string? Preview = null,
        string? SetQuery = null, string? Autocomplete = null);

    private async Task<List<Row>> BuildAsync(string input, CancellationToken ct)
    {
        var text = input.TrimStart();
        if (text.Length == 0)
            return CommandList(null);

        if (LooksLikeColour(text))
            return Colour(text);

        var space = text.IndexOf(' ');
        var command = (space < 0 ? text : text[..space]).ToLowerInvariant();
        var rest = space < 0 ? "" : text[(space + 1)..];

        switch (command)
        {
            case "guid":
                var guid = _newGuid();
                return
                [
                    ValueRow("lower", guid.ToString("D"), "GUID, lower case"),
                    ValueRow("upper", guid.ToString("D").ToUpperInvariant(), "GUID, upper case"),
                    ValueRow("plain", guid.ToString("N"), "GUID, no dashes"),
                ];
            case "hash":
                return rest.Length == 0
                    ? NeedsText(command)
                    : Hashing.Algorithms.Select(a => ValueRow(a, Hashing.Hex(a, rest), Hashing.Label(a))).ToList();
            case "sha256" or "sha1" or "md5" or "sha512":
                return rest.Length == 0 ? NeedsText(command) : [ValueRow(command, Hashing.Hex(command, rest), Hashing.Label(command))];
            case "b64":
                return rest.Length == 0 ? NeedsText(command) : [ValueRow(command, Base64Codec.Encode(rest), "Base64")];
            case "unb64":
                if (rest.Length == 0)
                    return NeedsText(command);
                return Base64Codec.TryDecode(rest, out var decoded)
                    ? [ValueRow(command, decoded, "Text from Base64")]
                    : [new Row("invalid", "Not valid Base64", "Standard or URL-safe, with or without padding")];
            case "url":
                return rest.Length == 0 ? NeedsText(command) : [ValueRow(command, UrlCodec.Encode(rest), "Percent-encoded")];
            case "unurl":
                return rest.Length == 0 ? NeedsText(command) : [ValueRow(command, UrlCodec.Decode(rest), "Decoded")];
            case "json":
                return await JsonRowsAsync(rest, ct).ConfigureAwait(false);
            case "ts":
                return Timestamp(rest);
        }

        // A start of command names ("sh") lists the commands that begin with it.
        if (space < 0)
        {
            var matches = CommandList(command);
            if (matches.Count > 0)
                return matches;
        }

        return [new Row("unknown", "Unknown command. Type 'dev' to see them all.")];
    }

    private static List<Row> CommandList(string? prefix)
    {
        var rows = Commands
            .Where(c => prefix is null || c.Name.StartsWith(prefix, StringComparison.Ordinal))
            .Select(c => new Row($"cmd.{c.Name}", c.Name, c.Hint, SetQuery: $"{Keyword} {c.Name} ", Autocomplete: $"{c.Name} "))
            .ToList();
        if (prefix is null)
            rows.Add(new Row("cmd.colour", "#ff8800", "A colour as hex, rgb and hsl (also rgb(...) and hsl(...))",
                SetQuery: $"{Keyword} #", Autocomplete: "#"));
        return rows;
    }

    private static List<Row> NeedsText(string command) => [new Row("hint", $"Type some text after '{Keyword} {command}'")];

    private static bool LooksLikeColour(string text) =>
        text.StartsWith('#')
        || text.StartsWith("rgb(", StringComparison.OrdinalIgnoreCase) || text.StartsWith("rgba(", StringComparison.OrdinalIgnoreCase)
        || text.StartsWith("hsl(", StringComparison.OrdinalIgnoreCase) || text.StartsWith("hsla(", StringComparison.OrdinalIgnoreCase);

    private static List<Row> Colour(string text) =>
        ColorTool.TryParse(text, out var color)
            ? ColorTool.Format(color).Select(l => ValueRow(l.Label.ToLowerInvariant(), l.Value, l.Label)).ToList()
            : [new Row("invalid", "Not a colour", "Try #ff8800, rgb(255,136,0) or hsl(32,100%,50%)")];

    private List<Row> Timestamp(string rest)
    {
        var arg = rest.Trim();
        if (arg.Length == 0)
            return TimestampTool.Now(_time.GetUtcNow(), _zone).Select(LabeledRow).ToList();

        var isNumber = long.TryParse(arg, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var number);
        if (isNumber ? TimestampTool.TryFromUnix(number, _zone, out var fromNumber) : TimestampTool.TryFromDate(arg, out fromNumber))
            return fromNumber.Select(LabeledRow).ToList();

        return [new Row("invalid", "Not a number or a date", "Try 1700000000 or 2023-11-14T22:13:20Z")];
    }

    private async Task<List<Row>> JsonRowsAsync(string rest, CancellationToken ct)
    {
        var option = rest.Trim().ToLowerInvariant();
        if (option is not ("" or "min"))
            return [new Row("hint", $"Type '{Keyword} json' or '{Keyword} json min'")];

        string? clipboard;
        try
        {
            clipboard = _host is null ? null : await _host.GetClipboardTextAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Warn($"The clipboard could not be read: {e.Message}");
            // Ignis's own words ("The clipboard text is too large.", "The clipboard is busy.") say it better than a guess.
            return e is PluginHostException { Message.Length: > 0 }
                ? [new Row("unreadable", e.Message, $"Reading the clipboard for '{Keyword} json' failed")]
                : [new Row("unreadable", "The clipboard could not be read", "Ignis needs the clipboard permission for this")];
        }

        if (string.IsNullOrWhiteSpace(clipboard))
            return [new Row("empty", "The clipboard has no text", "Copy some JSON first")];

        var minify = option == "min";
        var result = JsonTool.Format(clipboard, minify);
        if (!result.Ok)
            return [result.Line > 0
                ? new Row("invalid", $"Invalid JSON at line {result.Line}, column {result.Column}", "In the text on the clipboard")
                : new Row("invalid", $"Invalid JSON: {result.Text}", "In the text on the clipboard")];

        var title = minify
            ? $"Minified JSON · {result.Text.Length} characters"
            : $"Formatted JSON · {Lines(result.Text)}";
        return [new Row("json", title, "From the clipboard", result.Text, result.Text)];
    }

    private static string Lines(string text)
    {
        var n = text.AsSpan().Count('\n') + 1;
        return n == 1 ? "1 line" : $"{n} lines";
    }

    private static Row LabeledRow(Labeled l) => ValueRow(l.Label.ToLowerInvariant().Replace(' ', '-'), l.Value, l.Label);

    private static Row ValueRow(string key, string value, string subtitle) => new(key, value, subtitle, value);

    private PluginResult ToResult(Row row, string id)
    {
        if (row.SetQuery is { } setQuery)
        {
            return new PluginResult(id, row.Title)
            {
                Subtitle = row.Subtitle,
                Autocomplete = row.Autocomplete,
                Actions = [PluginAction.SetQuery(setQuery, "Use") with { IsDefault = true }],
            };
        }

        if (row.Value is not { } value)
            return new PluginResult(id, row.Title) { Subtitle = row.Subtitle };

        if (WireSize.Of(value) > HostMessageLimit)
        {
            _log?.Warn($"A value of {value.Length} characters is too large for the host's clipboard and paste calls; it is only shown.");
            return new PluginResult(id, $"Too large to copy: {value.Length.ToString("N0", CultureInfo.InvariantCulture)} characters")
            {
                Subtitle = row.Subtitle,
            };
        }

        Remember(id, value);
        var title = OneLine(value);
        var preview = row.Preview ?? (title == value ? null : value);
        if (preview is { Length: > PreviewLimit })
            preview = string.Concat(preview.AsSpan(0, PreviewLimit), "\n… (the preview is cut here; copy and paste use all of it)");

        var resultTitle = row.Title == value ? title : row.Title;
        var rowBytes = WireSize.Of(value) + WireSize.Of(preview ?? "") + WireSize.Of(resultTitle) + WireSize.Of(row.Subtitle ?? "") + 2_000;

        // A built-in copy is done by Ignis without a round trip; a row that would not fit in one page goes through the plugin.
        var copy = rowBytes > BuiltInRowLimit
            ? PluginAction.Custom("copy", "Copy") with { IsDefault = true, HideAtOnce = true }
            : PluginAction.Copy(value) with { IsDefault = true };

        return new PluginResult(id, resultTitle)
        {
            Subtitle = row.Subtitle,
            PreviewText = preview,
            Actions = [copy, PluginAction.Custom("paste", "Paste") with { Shortcut = "Alt+V", HideAtOnce = true }],
        };
    }

    private void Remember(string id, string value)
    {
        lock (_gate)
        {
            _values[id] = value;
            _order.Enqueue(id);
            _remembered += (long)value.Length * 2;
            while (_order.Count > RememberedValues || _remembered > RememberedBytes)
            {
                if (_values.Remove(_order.Dequeue(), out var dropped))
                    _remembered -= (long)dropped.Length * 2;
            }
        }
    }

    /// <summary>The value on one line, cut at <see cref="TitleLimit"/> characters: a result row is a single line.</summary>
    private static string OneLine(string value)
    {
        var sb = new StringBuilder(Math.Min(value.Length, TitleLimit + 1));
        var gap = false;
        foreach (var c in value)
        {
            if (c is '\r' or '\n' or '\t')
            {
                gap = sb.Length > 0;
                continue;
            }

            // Other control characters would be invisible or break the row: show their symbol (U+2400 and on).
            var shown = c < ' ' ? (char)(0x2400 + c) : c == '\u007f' ? '\u2421' : c;

            if (gap)
            {
                sb.Append(' ');
                gap = false;
            }

            sb.Append(shown);
            if (sb.Length > TitleLimit)
                return string.Concat(sb.ToString(0, TitleLimit), "…");
        }

        return sb.ToString();
    }
}
