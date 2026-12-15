# Dev Toolbox

An [Ignis](https://brudvik.com/ignis) plugin (`ignis.devtoolbox`) with small helpers for developers: new GUIDs, hashes, Base64, URL encoding, JSON formatting, timestamps and colours. It needs Ignis 2.2.0 or later. Everything is worked out on your PC; nothing is sent anywhere and nothing is stored.

## Using it

Type `dev` in Ignis, then a command and its text. `dev` alone lists the commands; Enter on one types it for you. A start of a command name (`dev sh`) lists the commands that begin with it. Commands are not case sensitive. The text is everything after the one space that follows the command, exactly as typed (spaces at the end count).

| Type | You get |
| --- | --- |
| `dev guid` | A new GUID in three forms: lower case, upper case, and without dashes. A new one each time you search |
| `dev sha256 abc` | The SHA-256 of the text, in lower-case hex (also `sha1`, `md5`, `sha512`) |
| `dev hash abc` | One row for each of SHA-256, SHA-1, MD5 and SHA-512 |
| `dev b64 hello` | The text as Base64 |
| `dev unb64 aGVsbG8` | The text from Base64. Standard and URL-safe Base64 both work, with or without `=` padding. Input that is not Base64 (or not UTF-8 text) gives the row "Not valid Base64", which does nothing |
| `dev url a b&c` | The text percent-encoded: `a%20b%26c` |
| `dev unurl a%20b` | The text decoded. A `+` stays a `+` (this is percent-decoding, not form decoding) |
| `dev json` | The JSON on the clipboard, formatted with 2-space indentation. The row says "Formatted JSON · N lines" and the preview pane shows all of it. Property order and the text of numbers (`1e3`, `2.50`) are kept as they are |
| `dev json min` | The JSON on the clipboard, with no spaces or line breaks |
| `dev ts` | Now, as Unix seconds, Unix milliseconds, UTC and local time |
| `dev ts 1700000000` | A Unix time as UTC (ISO 8601) and local time. A number above 100,000,000,000 is read as milliseconds |
| `dev ts 2023-11-14T22:13:20Z` | A date as Unix seconds and milliseconds. A date with no zone is read as UTC |
| `dev #ff8800`, `dev rgb(255,136,0)`, `dev hsl(32,100%,50%)` | The colour as hex, `rgb()` and `hsl()`. Short hex (`#f80`) and hex with alpha (`#ff880080`, `#f808`) work, and so do `rgba()` and `hsla()` |

Text that is not JSON (`dev json`) gives a row such as "Invalid JSON at line 3, column 9". An empty clipboard gives "The clipboard has no text". An unknown command gives one row, "Unknown command. Type 'dev' to see them all.", which does nothing.

## Keys

| Key | Action |
| --- | --- |
| Enter | Copy the value of the selected row |
| Alt+V | Paste the value into the window that was in front before Ignis opened |
| Tab (actions menu) | The same two actions |

Enter on a row of the `dev` list types that command in the search box instead.

Pasting uses Ignis's own paste: Ignis puts the text on the clipboard for the paste and then puts back what was there before (private text from a password manager is put back marked private). The plugin itself never leaves the value on the clipboard after a paste.

Ignis drops a result larger than 1 MB, and quotes and every character outside plain ASCII count as 6 bytes in a result. So when a row (value plus preview) would pass about 600 KB, the plugin copies the value itself instead of Ignis; its preview is cut at 50,000 characters, with a note. Copy and paste still use the whole value. A value too big for Ignis's host calls (about 3.5 MB once encoded) is not tried: its row says "Too large to copy: N characters" and has no actions. `dev json` on clipboard text over 1,000,000 characters says that the clipboard text is too large.

In a row's title, control characters (such as a NUL) show as their symbols (for example `␀`); what is copied and pasted is exact.

## Permissions

- `clipboard`: `dev json` reads the text on the clipboard. The plugin reads it only for that command, only when you ask for it, and does not change it (apart from the large-value copy described above).
- `paste`: Alt+V pastes the value into the window that was in front.

## What it reads or changes on your PC

It reads the clipboard text when you type `dev json` or `dev json min`, and writes to the clipboard only when you copy or paste a result. It keeps the last 64 result rows (and at most 32 MB of them) in memory so a key press can find the value of its row; they are gone when the plugin stops. It has no settings and writes no files. Texts you type after `dev` and clipboard texts are never written to the log.

## Building

The plugin is built with the Ignis Plugin SDK (`Ignis.Plugins.Sdk` 1.1.0) as a Native AOT executable.

```
dotnet build
dotnet test tests/Ignis.Plugin.DevToolbox.Tests
dotnet publish -c Release
```

`dotnet publish -c Release` writes the plugin's ZIP to `bin/Release`. The tests use fakes for the clipboard and the host, so they never touch the real clipboard.

## Publishing

To make a release:

1. Set `version` in `plugin.json` to the version you release (three numbers, such as `1.0.0`) and commit.
2. Tag the commit `v<version>` (for example `git tag v1.0.0`) and push the tag (`git push origin v1.0.0`).

The workflow in `.github/workflows/release.yml` then checks that the tag matches `version` (`build/check-tag.ps1`), builds the ZIP with `dotnet publish -c Release`, attests it and creates a GitHub release with the ZIP attached. The attestation proves that this ZIP was built from this commit by this repository's workflow. Check a downloaded ZIP with `gh attestation verify <zip> --repo <owner>/<repository>`.

The Ignis plugin list takes plugins with a public repository, a license and releases made by this workflow. What else it requires, how to send a plugin, and what the review looks at: https://github.com/mortenbrudvik/ignis-plugin-registry/blob/main/CONTRIBUTING.md

The plugin guide covers results and actions, item sources, settings, secrets, host services and everything in `plugin.json`: https://brudvik.com/ignis/plugins

## Licence

MIT, copyright Morten Brudvik.
