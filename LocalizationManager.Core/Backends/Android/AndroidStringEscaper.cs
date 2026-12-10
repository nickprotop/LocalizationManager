// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License

using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace LocalizationManager.Core.Backends.Android;

/// <summary>
/// Escaping rules of Android string resources (as applied by aapt2).
/// </summary>
public static class AndroidStringEscaper
{
    /// <summary>The xliff namespace used for &lt;xliff:g&gt; placeholders.</summary>
    public static readonly XNamespace XliffNamespace = "urn:oasis:names:tc:xliff:document:1.2";

    /// <summary>
    /// Escapes plain text for an Android string resource: backslash, apostrophe, double quote,
    /// line break and tab are backslash-escaped; a leading @ or ? is escaped (otherwise aapt reads
    /// a resource/attribute reference); leading, trailing and repeated spaces are written as
    ///   because aapt collapses unquoted whitespace.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <param name="atStart">Whether the text starts the element content.</param>
    /// <param name="atEnd">Whether the text ends the element content.</param>
    public static string Escape(string value, bool atStart = true, bool atEnd = true)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 8);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '\'': sb.Append(@"\'"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\t': sb.Append(@"\t"); break;
                case '\r': break; // CRLF → \n only
                case '@' or '?' when i == 0 && atStart:
                    sb.Append('\\').Append(c);
                    break;
                case ' ' when (i == 0 && atStart) || (i == value.Length - 1 && atEnd) || (i > 0 && value[i - 1] == ' '):
                    sb.Append("\\u0020");
                    break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>
    /// Unescapes Android string content in a single pass: backslash escapes (including \uXXXX)
    /// and unescaped double quotes (aapt removes them; they only mark preserved whitespace).
    /// </summary>
    /// <param name="value">Raw element content.</param>
    /// <param name="isMarkup">When true, &lt;tags&gt; (and their attribute quotes) are copied verbatim.</param>
    public static string Unescape(string value, bool isMarkup = false)
    {
        if (string.IsNullOrEmpty(value))
        {
            return value;
        }

        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];

            if (isMarkup && c == '<')
            {
                var end = value.IndexOf('>', i);
                if (end < 0)
                {
                    sb.Append(value, i, value.Length - i);
                    break;
                }
                sb.Append(value, i, end - i + 1);
                i = end;
                continue;
            }

            if (c == '\\' && i + 1 < value.Length)
            {
                var next = value[i + 1];
                switch (next)
                {
                    case 'n': sb.Append('\n'); i++; continue;
                    case 't': sb.Append('\t'); i++; continue;
                    case 'r': sb.Append('\r'); i++; continue;
                    case 'u' when i + 6 <= value.Length &&
                                  int.TryParse(value.AsSpan(i + 2, 4), NumberStyles.HexNumber, null, out var code):
                        sb.Append((char)code);
                        i += 5;
                        continue;
                    default:
                        // \\ \' \" \@ \? and any other escaped character
                        sb.Append(next);
                        i++;
                        continue;
                }
            }

            if (c == '"')
            {
                continue; // unescaped quotes delimit whitespace-preserving sections
            }

            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>
    /// True when the raw element text is one double-quoted string ("…"), aapt's form that keeps
    /// whitespace as written.
    /// </summary>
    public static bool IsQuoted(string rawText)
    {
        var text = rawText.Trim(' ', '\t', '\n', '\r');
        if (text.Length < 2 || text[0] != '"' || text[^1] != '"')
        {
            return false;
        }

        // No unescaped quote in between, and the closing quote is not escaped
        for (var i = 1; i < text.Length - 1; i++)
        {
            if (text[i] == '\\')
            {
                i++;
                if (i == text.Length - 1)
                {
                    return false;
                }
            }
            else if (text[i] == '"')
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>
    /// Escapes plain text as a double-quoted Android string: inside the quotes spaces and
    /// apostrophes are kept as they are; backslash, double quote, line break and tab are escaped.
    /// </summary>
    public static string EscapeQuoted(string value)
    {
        var sb = new StringBuilder(value.Length + 4).Append('"');
        foreach (var c in value)
        {
            switch (c)
            {
                case '\\': sb.Append(@"\\"); break;
                case '"': sb.Append("\\\""); break;
                case '\n': sb.Append(@"\n"); break;
                case '\t': sb.Append(@"\t"); break;
                case '\r': break;
                default: sb.Append(c); break;
            }
        }
        return sb.Append('"').ToString();
    }

    /// <summary>
    /// Builds the content nodes of a string/item element. Values that contain inline markup
    /// (&lt;b&gt;, &lt;xliff:g&gt;, …) are written as XML with only their text escaped; all other
    /// values become a single escaped text node.
    /// </summary>
    /// <param name="value">The text.</param>
    /// <param name="quoted">Write plain text as a double-quoted string (see <see cref="EscapeQuoted"/>).</param>
    public static IEnumerable<XNode> ToNodes(string value, bool quoted = false)
    {
        if (string.IsNullOrEmpty(value))
        {
            return Array.Empty<XNode>();
        }

        if (value.Contains('<') && TryParseMarkup(value, out var nodes))
        {
            EscapeTextNodes(nodes);
            return nodes;
        }

        return new XNode[] { new XText(quoted ? EscapeQuoted(value) : Escape(value)) };
    }

    private static bool TryParseMarkup(string value, out List<XNode> nodes)
    {
        nodes = new List<XNode>();
        try
        {
            var wrapper = XElement.Parse(
                $"<r xmlns:xliff=\"{XliffNamespace.NamespaceName}\">{value}</r>",
                LoadOptions.PreserveWhitespace);
            if (!wrapper.Elements().Any())
            {
                return false;
            }

            // Drop redundant xmlns:xliff declarations copied from the source document
            foreach (var element in wrapper.Descendants())
            {
                element.Attributes()
                    .Where(a => a.IsNamespaceDeclaration && a.Value == XliffNamespace.NamespaceName)
                    .Remove();
            }

            nodes = wrapper.Nodes().ToList();
            foreach (var node in nodes)
            {
                node.Remove();
            }
            return true;
        }
        catch (XmlException)
        {
            return false;
        }
    }

    private static void EscapeTextNodes(List<XNode> nodes)
    {
        var texts = nodes
            .SelectMany(n => n is XElement e ? e.DescendantNodes() : new[] { n })
            .OfType<XText>()
            .ToList();

        // Only the very first / last text of the whole value counts as start / end
        var first = nodes.FirstOrDefault() as XText;
        var last = nodes.LastOrDefault() as XText;
        foreach (var text in texts)
        {
            text.Value = Escape(text.Value, atStart: ReferenceEquals(text, first), atEnd: ReferenceEquals(text, last));
        }
    }
}
