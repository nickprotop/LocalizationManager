// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// Protects placeholders, markup and fixed terms from machine translation and verifies that a
/// translation kept all of them.
/// <para>
/// Protected form: an XML fragment where every protected token is wrapped in &lt;x&gt;…&lt;/x&gt;
/// (DeepL: tag_handling=xml, ignore_tags=x) and the remaining text is XML-escaped.
/// </para>
/// </summary>
public sealed class PlaceholderProtector
{
    // Order matters: whole xliff:g elements first, then tags, entities, format specifiers, braces, escapes.
    private const string BasePattern =
        @"<xliff:g\b[^>]*?(?:/>|>.*?</xliff:g>)" +                         // <xliff:g id="n">%1$d</xliff:g>
        @"|</?[A-Za-z][\w:.-]*(?:\s+[^<>]*?)?/?>" +                         // inline HTML / XML tags
        @"|&(?:#\d+|#x[0-9A-Fa-f]+|[A-Za-z][A-Za-z0-9]*);" +                // &amp; &#160;
        @"|%%" +                                                             // literal percent
        @"|%(?:\d+\$)?[-#+0,(]*\d*(?:\.\d+)?[sdfeEgGxXoaAcbBhHnStT@]" +      // %s %1$s %.2f %@
        @"|\$\{[^{}]+\}" +                                                   // ${name}
        @"|\{\{[^{}]+\}\}" +                                                 // {{name}}
        @"|\{[A-Za-z0-9_.]+(?:[:,][^{}]*)?\}" +                              // {0} {name} {0:N2}
        @"|\\u[0-9A-Fa-f]{4}|\\[ntr'""@?\\]" +                               // literal escapes \n \'
        @"|\r\n|\n|\r|\t";                                                   // real line breaks / tabs

    private static readonly Regex DefaultTokenRegex = new(BasePattern, RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex ProtectedTagRegex = new("<x>(.*?)</x>", RegexOptions.Compiled | RegexOptions.Singleline);

    private readonly Regex _tokenRegex;

    /// <summary>
    /// Creates a protector.
    /// </summary>
    /// <param name="doNotTranslateTerms">Terms (product or feature names) kept verbatim, matched as whole words.</param>
    public PlaceholderProtector(IEnumerable<string>? doNotTranslateTerms = null)
    {
        var terms = doNotTranslateTerms?
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .Select(t => t.Trim())
            .Distinct()
            .OrderByDescending(t => t.Length)
            .ToList();

        _tokenRegex = terms is { Count: > 0 }
            ? new Regex(
                BasePattern + "|" + string.Join("|", terms.Select(t => $@"(?<![\w]){Regex.Escape(t)}(?![\w])")),
                RegexOptions.Compiled | RegexOptions.Singleline)
            : DefaultTokenRegex;
    }

    /// <summary>
    /// A protected span: the token text, where it starts, and the placeholder it is built around
    /// (equal to <see cref="Value"/> unless text is glued to the placeholder).
    /// </summary>
    private readonly record struct Span(int Start, string Value, string Core)
    {
        public int End => Start + Value.Length;
    }

    /// <summary>
    /// Finds the protected spans. Text glued to a placeholder belongs to it: unit letters and a
    /// percent sign after it ("%1$ds", "%1$dpx", "%1$d%", "%1$d%%") and a symbol before it
    /// ("#%1$d", "#{0}", "$%1$s"), because translating or dropping them changes the meaning.
    /// </summary>
    private List<Span> FindSpans(string text)
    {
        var matches = _tokenRegex.Matches(text);
        var spans = new List<Span>(matches.Count);
        for (var i = 0; i < matches.Count; i++)
        {
            var match = matches[i];
            if (!IsPlaceholder(match.Value))
            {
                spans.Add(new Span(match.Index, match.Value, match.Value));
                continue;
            }

            var start = match.Index;
            var previousEnd = spans.Count > 0 ? spans[^1].End : 0;
            if (start - 1 >= previousEnd && IsGluedSymbolBefore(text[start - 1]))
            {
                start--;
            }

            var end = match.Index + match.Length;
            var nextStart = i + 1 < matches.Count ? matches[i + 1].Index : text.Length;
            if (i + 1 < matches.Count && nextStart == end && matches[i + 1].Value == "%%")
            {
                end += 2; // "%1$d%%": the literal percent belongs to the number
                i++;
            }
            else if (end < nextStart && text[end] == '%')
            {
                end++;
            }
            else
            {
                while (end < nextStart && IsGluedLetter(text[end]))
                {
                    end++;
                }
            }

            spans.Add(new Span(start, text[start..end], match.Value));
        }
        return spans;
    }

    /// <summary>Format specifiers and brace placeholders; not tags, escapes, entities or terms.</summary>
    private static bool IsPlaceholder(string token)
        => token.StartsWith('%') && token != "%%" || token.StartsWith('{') || token.StartsWith("${");

    private static bool IsGluedSymbolBefore(char c)
        => c is '#' or '№' or '+' || char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.CurrencySymbol;

    /// <summary>
    /// Letters of scripts that separate words with spaces (Latin, Greek, Cyrillic, Armenian).
    /// In Chinese, Japanese, Thai and similar scripts a letter right after a placeholder is normal.
    /// </summary>
    private static bool IsGluedLetter(char c) => c < '\u0590' && char.IsLetter(c) || c is '°' or '‰';

    /// <summary>
    /// Returns every protected token in order of appearance.
    /// </summary>
    public IReadOnlyList<string> FindTokens(string? text)
        => string.IsNullOrEmpty(text)
            ? Array.Empty<string>()
            : FindSpans(text).Select(s => s.Value).ToList();

    /// <summary>
    /// The text with all protected tokens replaced by a space.
    /// </summary>
    public string StripTokens(string text) => Replace(text, _ => " ");

    /// <summary>
    /// True when the text has nothing to translate besides tokens, whitespace, digits and punctuation.
    /// </summary>
    public bool HasTranslatableContent(string text)
        => Replace(text, _ => "").Any(char.IsLetter);

    /// <summary>
    /// Converts text into the protected XML form.
    /// </summary>
    /// <param name="text">The source text.</param>
    /// <param name="padPlaceholders">
    /// Stronger form for a retry: the spaces next to a placeholder go inside its tag
    /// ("&lt;x&gt;%1$d &lt;/x&gt;days"), so the provider cannot glue a word onto the placeholder.
    /// <see cref="Restore"/> drops such a space where the translation does not need it.
    /// </param>
    public string Protect(string text, bool padPlaceholders = false)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (var span in FindSpans(text))
        {
            var start = span.Start;
            var end = span.End;
            if (padPlaceholders && IsPlaceholder(span.Core))
            {
                while (start > last && IsHorizontalSpace(text[start - 1]))
                {
                    start--;
                }
                while (end < text.Length && IsHorizontalSpace(text[end]))
                {
                    end++;
                }
            }

            sb.Append(EscapeXml(text[last..start]));
            sb.Append("<x>").Append(EscapeXml(text[start..end])).Append("</x>");
            last = end;
        }
        sb.Append(EscapeXml(text[last..]));
        return sb.ToString();
    }

    /// <summary>Spaces within a line (not line breaks or tabs, which are protected tokens).</summary>
    internal static bool IsHorizontalSpace(char c) => c is ' ' or '\u00A0' or '\u202F' or '\u2007' or '\u2009';

    /// <summary>
    /// Applies <paramref name="transform"/> to the text between protected tokens and keeps the
    /// tokens themselves unchanged.
    /// </summary>
    public string TransformText(string text, Func<string, string> transform)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (var span in FindSpans(text))
        {
            sb.Append(transform(text[last..span.Start])).Append(span.Value);
            last = span.End;
        }
        sb.Append(transform(text[last..]));
        return sb.ToString();
    }

    private string Replace(string text, Func<string, string> replacement)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (var span in FindSpans(text))
        {
            sb.Append(text, last, span.Start - last).Append(replacement(span.Value));
            last = span.End;
        }
        sb.Append(text, last, text.Length - last);
        return sb.ToString();
    }

    /// <summary>
    /// Converts a translated protected XML fragment back to plain text.
    /// Returns null if the fragment contains markup that was not ours (DeepL broke the structure).
    /// </summary>
    public string? Restore(string translatedXml)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match match in ProtectedTagRegex.Matches(translatedXml))
        {
            var outside = translatedXml[last..match.Index];
            if (outside.Contains('<') || outside.Contains('>'))
            {
                return null;
            }
            sb.Append(WebUtility.HtmlDecode(outside));
            last = match.Index + match.Length;
            sb.Append(Unpad(WebUtility.HtmlDecode(match.Groups[1].Value), sb, WebUtility.HtmlDecode(translatedXml[last..])));
        }

        var tail = translatedXml[last..];
        if (tail.Contains('<') || tail.Contains('>'))
        {
            return null;
        }
        sb.Append(WebUtility.HtmlDecode(tail));
        return sb.ToString();
    }

    /// <summary>
    /// A padded placeholder (see <see cref="Protect"/>) keeps its spaces only where the
    /// translation needs them: not at the start or end of the text, not next to a space the
    /// translation already has, and not before punctuation.
    /// </summary>
    private static string Unpad(string content, StringBuilder before, string after)
    {
        var core = content.Trim(' ', '\u00A0', '\u202F', '\u2007', '\u2009');
        if (core.Length == 0 || core.Length == content.Length)
        {
            return content; // not padded (line breaks and tabs are tokens of their own)
        }

        var leading = content[..content.IndexOf(core, StringComparison.Ordinal)];
        var trailing = content[(leading.Length + core.Length)..];

        if (before.Length == 0 || char.IsWhiteSpace(before[^1]) || before[^1] is '(' or '[' or '{' or '«' or '“' or '„' or '"')
        {
            leading = "";
        }
        if (after.Length == 0 || char.IsWhiteSpace(after[0]) || after[0] is '.' or ',' or ';' or ':' or '!' or '?' or ')' or ']' or '}' or '»' or '”' or '"' or '…')
        {
            trailing = "";
        }
        return leading + core + trailing;
    }

    /// <summary>
    /// Compares the tokens of source and translation. Every token of the source must appear in the
    /// translation exactly as often, and the translation must not add tokens.
    /// </summary>
    /// <returns>Null when they match, otherwise a human-readable reason.</returns>
    public string? Verify(string source, string translation)
    {
        var sourceSpans = FindSpans(source);
        var translationSpans = FindSpans(translation);
        var expected = Count(sourceSpans.Select(s => s.Value));
        var actual = Count(translationSpans.Select(s => s.Value));

        var problems = new List<string>();

        // A placeholder that gained or lost glued text ("%1$d" → "%1$de", "#{0}" → "{0}")
        var cores = sourceSpans.Concat(translationSpans).GroupBy(s => s.Value).ToDictionary(g => g.Key, g => g.First().Core);
        foreach (var token in expected.Keys.ToList())
        {
            while (expected[token] > actual.GetValueOrDefault(token))
            {
                var changed = actual.Keys.FirstOrDefault(t =>
                    actual[t] > expected.GetValueOrDefault(t) && cores[t] == cores[token]);
                if (changed == null)
                {
                    break;
                }

                problems.Add($"'{token}' became '{changed}'");
                expected[token]--;
                actual[changed]--;
            }
        }

        foreach (var (token, count) in expected)
        {
            var got = actual.GetValueOrDefault(token);
            if (got != count)
            {
                problems.Add($"{Describe(token)} expected {count}×, found {got}×");
            }
        }
        foreach (var (token, count) in actual)
        {
            if (count > 0 && !expected.ContainsKey(token))
            {
                problems.Add($"unexpected {Describe(token)} ({count}×)");
            }
        }

        return problems.Count == 0 ? null : "placeholders changed: " + string.Join("; ", problems);
    }

    private static Dictionary<string, int> Count(IEnumerable<string> tokens)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var token in tokens)
        {
            counts[token] = counts.GetValueOrDefault(token) + 1;
        }
        return counts;
    }

    private static string Describe(string token) => token switch
    {
        "\n" => "line break",
        "\r\n" => "line break",
        "\r" => "carriage return",
        "\t" => "tab",
        _ => $"'{token}'"
    };

    private static string EscapeXml(string text)
        => text.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");
}
