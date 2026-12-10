// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Text;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// Puts the source's deliberate whitespace back into a translation. Providers collapse double
/// spaces, turn spaces into non-breaking ones and trim the ends; the source's whitespace is
/// restored where the translation kept the same thing next to it:
/// <list type="bullet">
/// <item>at the start and end of the text;</item>
/// <item>around separators that stand alone ("Today  ·  %1$s", "{0}  |  {1}") and around
/// placeholders, when the translation has the same separator or placeholder with whitespace on
/// that side and the same kind of neighbour beyond it.</item>
/// </list>
/// Whitespace the translation chose itself (other words, another separator, its own
/// typography such as a narrow space before a French colon) is kept.
/// </summary>
public static class WhitespaceRestorer
{
    /// <summary>Returns the translation with the source's whitespace restored (see the class remarks).</summary>
    public static string Restore(string source, string translation, PlaceholderProtector protector)
    {
        if (string.IsNullOrEmpty(source) || string.IsNullOrEmpty(translation))
        {
            return translation;
        }

        var src = Split(source);
        var dst = Split(translation);
        if (dst.Pieces.Count == 0)
        {
            return translation;
        }

        // The start and end of the text
        dst.Spaces[0] = src.Spaces[0];
        dst.Spaces[^1] = src.Spaces[^1];

        // Separators and placeholders that appear equally often in source and translation
        foreach (var anchor in src.Pieces.Where(p => IsAnchor(p, protector)).Distinct())
        {
            var inSource = Indexes(src.Pieces, anchor);
            var inTranslation = Indexes(dst.Pieces, anchor);
            if (inSource.Count != inTranslation.Count)
            {
                continue;
            }

            for (var k = 0; k < inSource.Count; k++)
            {
                int s = inSource[k], t = inTranslation[k];
                // Before the piece: Spaces[i]; after it: Spaces[i + 1]
                if (s > 0 && t > 0 && dst.Spaces[t].Length > 0 && src.Spaces[s].Length > 0 &&
                    SameKind(src.Pieces[s - 1], dst.Pieces[t - 1], atEnd: true))
                {
                    dst.Spaces[t] = src.Spaces[s];
                }

                if (s + 1 < src.Pieces.Count && t + 1 < dst.Pieces.Count &&
                    dst.Spaces[t + 1].Length > 0 && src.Spaces[s + 1].Length > 0 &&
                    SameKind(src.Pieces[s + 1], dst.Pieces[t + 1], atEnd: false))
                {
                    dst.Spaces[t + 1] = src.Spaces[s + 1];
                }
            }
        }

        var sb = new StringBuilder(translation.Length + 8);
        for (var i = 0; i < dst.Pieces.Count; i++)
        {
            sb.Append(dst.Spaces[i]).Append(dst.Pieces[i]);
        }
        return sb.Append(dst.Spaces[^1]).ToString();
    }

    /// <summary>
    /// Text as alternating whitespace runs and pieces: Spaces[0], Pieces[0], Spaces[1], …,
    /// Pieces[n-1], Spaces[n]. Line breaks and tabs belong to the pieces (they are protected tokens).
    /// </summary>
    private sealed record Parts(List<string> Spaces, List<string> Pieces);

    private static Parts Split(string text)
    {
        var spaces = new List<string>();
        var pieces = new List<string>();
        var i = 0;
        while (true)
        {
            var start = i;
            while (i < text.Length && PlaceholderProtector.IsHorizontalSpace(text[i]))
            {
                i++;
            }
            spaces.Add(text[start..i]);
            if (i >= text.Length)
            {
                break;
            }

            start = i;
            while (i < text.Length && !PlaceholderProtector.IsHorizontalSpace(text[i]))
            {
                i++;
            }
            pieces.Add(text[start..i]);
        }
        return new Parts(spaces, pieces);
    }

    /// <summary>A standalone separator (no letters or digits, e.g. "·", "|", "—") or a single protected token.</summary>
    private static bool IsAnchor(string piece, PlaceholderProtector protector)
        => !piece.Any(char.IsLetterOrDigit) && !piece.Contains('\n') ||
           protector.FindTokens(piece) is [var only] && only == piece;

    private static List<int> Indexes(List<string> pieces, string value)
        => pieces.Select((p, i) => (p, i)).Where(x => x.p == value).Select(x => x.i).ToList();

    /// <summary>
    /// The neighbours beyond the whitespace match: both words (any letters or digits, since the
    /// words are translated) or the same character.
    /// </summary>
    private static bool SameKind(string sourceNeighbour, string translationNeighbour, bool atEnd)
    {
        var a = atEnd ? sourceNeighbour[^1] : sourceNeighbour[0];
        var b = atEnd ? translationNeighbour[^1] : translationNeighbour[0];
        return a == b || char.IsLetterOrDigit(a) && char.IsLetterOrDigit(b);
    }
}
