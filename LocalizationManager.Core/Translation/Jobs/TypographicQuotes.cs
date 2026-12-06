// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// The typographic quotes a translation file already uses. Straight quotes in new translations
/// are converted to them, so the file stays consistent (and needs no backslash escapes).
/// </summary>
public sealed class TypographicQuotes
{
    private static readonly (char Open, char Close)[] DoubleStyles =
    {
        ('“', '”'), // English, Italian (also « » in Italian)
        ('«', '»'), // French, Italian, Spanish, Russian, Greek
        ('„', '“'), // German, Czech, Polish
    };

    private TypographicQuotes(char? apostrophe, (char Open, char Close)? doubleQuotes)
    {
        Apostrophe = apostrophe;
        DoubleQuotes = doubleQuotes;
    }

    /// <summary>Replacement for ' (’), or null to keep straight apostrophes.</summary>
    public char? Apostrophe { get; }

    /// <summary>Replacement pair for "…", or null to keep straight double quotes.</summary>
    public (char Open, char Close)? DoubleQuotes { get; }

    /// <summary>
    /// Detects the style from the file's existing texts; null when it uses no typographic quotes.
    /// </summary>
    public static TypographicQuotes? Detect(IEnumerable<string?> values)
    {
        var apostrophes = 0;
        var counts = new int[DoubleStyles.Length];
        foreach (var value in values)
        {
            if (string.IsNullOrEmpty(value))
            {
                continue;
            }

            foreach (var c in value)
            {
                if (c == '’')
                {
                    apostrophes++;
                }
                for (var i = 0; i < DoubleStyles.Length; i++)
                {
                    if (c == DoubleStyles[i].Open)
                    {
                        counts[i]++;
                    }
                }
            }
        }

        var best = Array.IndexOf(counts, counts.Max());
        (char, char)? doubleQuotes = counts[best] > 0 ? DoubleStyles[best] : null;
        char? apostrophe = apostrophes > 0 || doubleQuotes != null ? '’' : null;
        return apostrophe == null && doubleQuotes == null ? null : new TypographicQuotes(apostrophe, doubleQuotes);
    }

    /// <summary>A converter for one text (it tracks whether a double quote opens or closes).</summary>
    public Converter Begin() => new(this);

    /// <summary>Converts the straight quotes of the text pieces of one translation.</summary>
    public sealed class Converter
    {
        private readonly TypographicQuotes _style;
        private bool _open;

        internal Converter(TypographicQuotes style) => _style = style;

        public string Convert(string text)
        {
            var chars = text.ToCharArray();
            for (var i = 0; i < chars.Length; i++)
            {
                if (chars[i] == '\'' && _style.Apostrophe is { } apostrophe)
                {
                    chars[i] = apostrophe;
                }
                else if (chars[i] == '"' && _style.DoubleQuotes is { } pair)
                {
                    chars[i] = _open ? pair.Close : pair.Open;
                    _open = !_open;
                }
            }
            return new string(chars);
        }
    }
}
