using System.Text;

namespace TwitchStreamRecorder.Core.Telegram;

public enum SpanKind { Bold, Italic, Underline, Strikethrough, Spoiler, Code, Link, Blockquote, ExpandableBlockquote, CustomEmoji }

/// <param name="Offset">Start in UTF-16 code units (what Telegram expects).</param>
/// <param name="Value">URL for <see cref="SpanKind.Link"/>, emoji id for <see cref="SpanKind.CustomEmoji"/>.</param>
public sealed record TextSpan(SpanKind Kind, int Offset, int Length, string? Value = null);

/// <summary>Plain text plus formatting ranges: a Telegram message with entities.</summary>
public sealed record FormattedText(string Text, IReadOnlyList<TextSpan> Spans);

/// <summary>
/// Converts Markdown into Telegram text + entities. The syntax follows Telegram's "Rich Markdown"
/// (GitHub-flavoured), limited to what Telegram supports in ordinary messages and media captions:
/// <code>
/// **bold** or __bold__     *italic* or _italic_     ~~strikethrough~~     ||spoiler||     `code`
/// [text](https://url)      ![👍](tg://emoji?id=…)   > quote (line prefix)
/// &lt;u&gt;underline&lt;/u&gt;  &lt;blockquote expandable&gt;…&lt;/blockquote&gt;  and the HTML tags b, i, s, code, tg-spoiler, a href
/// </code>
/// A backslash makes the next character literal (<c>\*</c>). A delimiter without a closing pair stays as text.
/// Entities are produced directly, so the result works both for text messages and for captions under media.
/// </summary>
public static class TelegramMarkdown
{
    private const string SpecialChars = "\\*_~|`[]()<>!{}";

    /// <summary>Escapes a value inserted into a template, so it is shown literally.</summary>
    public static string Escape(string? value)
    {
        if (string.IsNullOrEmpty(value)) return "";
        var sb = new StringBuilder(value.Length + 8);
        foreach (var c in value)
        {
            if (SpecialChars.Contains(c)) sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }

    public static FormattedText Render(string markdown)
    {
        var source = QuoteLinesToTags(markdown.Replace("\r\n", "\n"));
        var output = new StringBuilder();
        var spans = new List<TextSpan>();

        ParseInline(source, 0, source.Length, output, spans);

        // Telegram drops leading/trailing whitespace; keep offsets consistent with what it shows.
        var text = output.ToString();
        int lead = text.Length - text.TrimStart().Length;
        text = text.Trim();

        var result = new List<TextSpan>();
        foreach (var s in spans)
        {
            int start = Math.Max(0, s.Offset - lead);
            int end = Math.Min(text.Length, s.Offset + s.Length - lead);
            if (end > start) result.Add(s with { Offset = start, Length = end - start });
        }

        result.Sort((a, b) => a.Offset != b.Offset ? a.Offset.CompareTo(b.Offset) : b.Length.CompareTo(a.Length));
        return new FormattedText(text, result);
    }

    // ---- block level: "> quote" lines ---------------------------------------------------------

    /// <summary>Turns runs of lines starting with "&gt;" into &lt;blockquote&gt; tags handled by the inline parser.</summary>
    private static string QuoteLinesToTags(string s)
    {
        var lines = s.Split('\n');
        var sb = new StringBuilder(s.Length + 32);
        bool inQuote = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            bool quoted = line.StartsWith('>');

            if (quoted && !inQuote) { sb.Append("<blockquote>"); inQuote = true; }
            if (!quoted && inQuote) { sb.Append("</blockquote>"); inQuote = false; }

            if (quoted)
                line = line.Length > 1 && line[1] == ' ' ? line[2..] : line[1..];

            if (inQuote && (i + 1 >= lines.Length || !lines[i + 1].StartsWith('>')))
            {
                sb.Append(line).Append("</blockquote>");
                inQuote = false;
            }
            else
            {
                sb.Append(line);
            }

            if (i < lines.Length - 1) sb.Append('\n');
        }

        return sb.ToString();
    }

    // ---- inline ---------------------------------------------------------------------------------

    private static readonly (string Delimiter, SpanKind Kind)[] Pairs =
    [
        ("**", SpanKind.Bold), ("__", SpanKind.Bold), ("~~", SpanKind.Strikethrough), ("||", SpanKind.Spoiler),
        ("*", SpanKind.Italic), ("_", SpanKind.Italic)
    ];

    private static readonly Dictionary<string, SpanKind> Tags = new()
    {
        ["b"] = SpanKind.Bold, ["strong"] = SpanKind.Bold,
        ["i"] = SpanKind.Italic, ["em"] = SpanKind.Italic,
        ["u"] = SpanKind.Underline, ["ins"] = SpanKind.Underline,
        ["s"] = SpanKind.Strikethrough, ["del"] = SpanKind.Strikethrough, ["strike"] = SpanKind.Strikethrough,
        ["tg-spoiler"] = SpanKind.Spoiler,
        ["code"] = SpanKind.Code,
        ["a"] = SpanKind.Link,
        ["blockquote"] = SpanKind.Blockquote,
    };

    private static void ParseInline(string s, int from, int to, StringBuilder output, List<TextSpan> spans)
    {
        int i = from;
        while (i < to)
        {
            char c = s[i];

            // escaped character
            if (c == '\\' && i + 1 < to && SpecialChars.Contains(s[i + 1]))
            {
                output.Append(s[i + 1]);
                i += 2;
                continue;
            }

            // inline code: content is literal
            if (c == '`')
            {
                int close = s.IndexOf('`', i + 1, to - i - 1);
                if (close > i + 1)
                {
                    int start = output.Length;
                    output.Append(s, i + 1, close - i - 1);
                    spans.Add(new TextSpan(SpanKind.Code, start, close - i - 1));
                    i = close + 1;
                    continue;
                }
            }

            // HTML-style tag
            if (c == '<' && TryParseTag(s, i, to, output, spans, out var next))
            {
                i = next;
                continue;
            }

            // custom emoji ![👍](tg://emoji?id=…)
            if (c == '!' && i + 1 < to && s[i + 1] == '[' && TryParseLink(s, i + 1, to, out var alt, out var url, out var end)
                && url.StartsWith("tg://emoji?id=", StringComparison.Ordinal))
            {
                int start = output.Length;
                ParseInline(s, alt.Start, alt.End, output, spans);
                spans.Add(new TextSpan(SpanKind.CustomEmoji, start, output.Length - start, url["tg://emoji?id=".Length..]));
                i = end;
                continue;
            }

            // link [text](url)
            if (c == '[' && TryParseLink(s, i, to, out var label, out var href, out var linkEnd))
            {
                int start = output.Length;
                ParseInline(s, label.Start, label.End, output, spans);
                if (output.Length > start)
                    spans.Add(new TextSpan(SpanKind.Link, start, output.Length - start, href));
                i = linkEnd;
                continue;
            }

            // paired delimiters
            bool matched = false;
            foreach (var (d, kind) in Pairs)
            {
                if (string.CompareOrdinal(s, i, d, 0, d.Length) != 0) continue;
                if (!CanOpen(s, i, d, from)) break;

                int close = FindCloser(s, i + d.Length, to, d);
                if (close < 0) break;

                int start = output.Length;
                ParseInline(s, i + d.Length, close, output, spans);
                if (output.Length > start)
                    spans.Add(new TextSpan(kind, start, output.Length - start));
                i = close + d.Length;
                matched = true;
                break;
            }
            if (matched) continue;

            // no markup: copy the run of the same character (so "|||" or "***" without a pair stay intact)
            int run = i + 1;
            if (c is '*' or '_' or '~' or '|')
                while (run < to && s[run] == c) run++;
            output.Append(s, i, run - i);
            i = run;
        }
    }

    private static bool CanOpen(string s, int i, string d, int regionStart)
    {
        int after = i + d.Length;
        if (after >= s.Length || char.IsWhiteSpace(s[after])) return false;     // "* item" / "a * b" are not markup
        if (d == "_" || d == "__")                                              // snake_case is not italic
            return i == regionStart || !char.IsLetterOrDigit(s[i - 1]);
        return true;
    }

    private static int FindCloser(string s, int from, int to, string d)
    {
        int i = from;
        while (i <= to - d.Length)
        {
            if (s[i] == '\\') { i += 2; continue; }
            if (s[i] == '`')
            {
                int close = s.IndexOf('`', i + 1, to - i - 1);
                if (close > 0) { i = close + 1; continue; }
            }

            if (string.CompareOrdinal(s, i, d, 0, d.Length) == 0 && i > from && !char.IsWhiteSpace(s[i - 1]))
            {
                bool single = d.Length == 1;
                bool partOfDouble = single && (i + 1 < to && s[i + 1] == d[0] || s[i - 1] == d[0]);
                bool wordAfter = d[0] == '_' && i + d.Length < s.Length && char.IsLetterOrDigit(s[i + d.Length]);
                if (!partOfDouble && !wordAfter) return i;
                if (single && i + 1 < to && s[i + 1] == d[0]) { i += 2; continue; }   // skip "**" when looking for "*"
            }
            i++;
        }
        return -1;
    }

    /// <summary>[label](url) starting at <paramref name="i"/> (the '[').</summary>
    private static bool TryParseLink(string s, int i, int to, out (int Start, int End) label, out string url, out int end)
    {
        label = default;
        url = "";
        end = i;

        int depth = 0, j = i;
        for (; j < to; j++)
        {
            if (s[j] == '\\') { j++; continue; }
            if (s[j] == '[') depth++;
            else if (s[j] == ']' && --depth == 0) break;
        }
        if (j >= to || j + 1 >= to || s[j + 1] != '(') return false;

        var sb = new StringBuilder();
        int k = j + 2;
        for (; k < to && s[k] != ')'; k++)
        {
            if (s[k] == '\\' && k + 1 < to) k++;
            sb.Append(s[k]);
        }
        if (k >= to) return false;

        url = sb.ToString().Trim();
        if (url.Length == 0) return false;

        label = (i + 1, j);
        end = k + 1;
        return true;
    }

    private static bool TryParseTag(string s, int i, int to, StringBuilder output, List<TextSpan> spans, out int next)
    {
        next = i;
        int gt = s.IndexOf('>', i, to - i);
        if (gt < 0) return false;

        var inner = s[(i + 1)..gt].Trim();
        if (inner.Length == 0 || inner[0] == '/') return false;

        int sp = inner.IndexOfAny([' ', '\t']);
        var name = (sp < 0 ? inner : inner[..sp]).ToLowerInvariant();
        var attrs = sp < 0 ? "" : inner[(sp + 1)..];

        bool spanClass = name == "span" && attrs.Contains("tg-spoiler", StringComparison.Ordinal);
        if (!Tags.TryGetValue(name, out var kind) && !spanClass) return false;
        if (spanClass) kind = SpanKind.Spoiler;

        // find the matching closing tag (same-name tags may nest)
        var open = "<" + name;
        var close = "</" + name + ">";
        int depth = 1, pos = gt + 1, closeAt = -1;
        while (pos < to)
        {
            int o = s.IndexOf(open, pos, to - pos, StringComparison.OrdinalIgnoreCase);
            int c = s.IndexOf(close, pos, to - pos, StringComparison.OrdinalIgnoreCase);
            if (c < 0) break;
            if (o >= 0 && o < c) { depth++; pos = o + open.Length; continue; }
            if (--depth == 0) { closeAt = c; break; }
            pos = c + close.Length;
        }
        if (closeAt < 0) return false;

        string? value = null;
        if (kind == SpanKind.Link)
        {
            value = Attribute(attrs, "href");
            if (string.IsNullOrWhiteSpace(value)) return false;
        }
        if (kind == SpanKind.Blockquote && attrs.Contains("expandable", StringComparison.OrdinalIgnoreCase))
            kind = SpanKind.ExpandableBlockquote;

        int start = output.Length;
        if (kind == SpanKind.Code)
            output.Append(s, gt + 1, closeAt - gt - 1);
        else
            ParseInline(s, gt + 1, closeAt, output, spans);

        if (output.Length > start)
            spans.Add(new TextSpan(kind, start, output.Length - start, value));

        next = closeAt + close.Length;
        return true;
    }

    private static string? Attribute(string attrs, string name)
    {
        int idx = attrs.IndexOf(name + "=", StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return null;
        int v = idx + name.Length + 1;
        if (v >= attrs.Length) return null;

        char q = attrs[v];
        if (q is '"' or '\'')
        {
            int end = attrs.IndexOf(q, v + 1);
            return end < 0 ? null : attrs[(v + 1)..end];
        }

        int stop = attrs.IndexOfAny([' ', '\t'], v);
        return stop < 0 ? attrs[v..] : attrs[v..stop];
    }
}
