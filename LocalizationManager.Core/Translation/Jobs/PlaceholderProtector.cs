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
    /// Returns every protected token in order of appearance.
    /// </summary>
    public IReadOnlyList<string> FindTokens(string? text)
        => string.IsNullOrEmpty(text)
            ? Array.Empty<string>()
            : _tokenRegex.Matches(text).Select(m => m.Value).ToList();

    /// <summary>
    /// The text with all protected tokens replaced by a space.
    /// </summary>
    public string StripTokens(string text) => _tokenRegex.Replace(text, " ");

    /// <summary>
    /// True when the text has nothing to translate besides tokens, whitespace, digits and punctuation.
    /// </summary>
    public bool HasTranslatableContent(string text)
        => _tokenRegex.Replace(text, "").Any(char.IsLetter);

    /// <summary>
    /// Converts text into the protected XML form.
    /// </summary>
    public string Protect(string text)
    {
        var sb = new StringBuilder();
        var last = 0;
        foreach (Match match in _tokenRegex.Matches(text))
        {
            sb.Append(EscapeXml(text[last..match.Index]));
            sb.Append("<x>").Append(EscapeXml(match.Value)).Append("</x>");
            last = match.Index + match.Length;
        }
        sb.Append(EscapeXml(text[last..]));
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
            sb.Append(WebUtility.HtmlDecode(match.Groups[1].Value));
            last = match.Index + match.Length;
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
    /// Compares the tokens of source and translation. Every token of the source must appear in the
    /// translation exactly as often, and the translation must not add tokens.
    /// </summary>
    /// <returns>Null when they match, otherwise a human-readable reason.</returns>
    public string? Verify(string source, string translation)
    {
        var expected = Count(FindTokens(source));
        var actual = Count(FindTokens(translation));

        var problems = new List<string>();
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
            if (!expected.ContainsKey(token))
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
