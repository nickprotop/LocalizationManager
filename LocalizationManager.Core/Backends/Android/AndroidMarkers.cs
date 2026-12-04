// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License

using System.Text.RegularExpressions;
using System.Xml.Linq;
using LocalizationManager.Core.Models;

namespace LocalizationManager.Core.Backends.Android;

/// <summary>
/// Markers stored in <see cref="ResourceEntry.Comment"/> to round-trip Android attributes that the
/// generic model has no field for.
/// </summary>
public static partial class AndroidMarkers
{
    /// <summary>translatable="false".</summary>
    public const string TranslatableFalse = "[translatable=false]";

    /// <summary>Prefix of the tools:ignore marker, e.g. "[tools:ignore=MissingTranslation]".</summary>
    public const string ToolsIgnorePrefix = "[tools:ignore=";

    /// <summary>The tools namespace (xmlns:tools).</summary>
    public static readonly XNamespace ToolsNamespace = "http://schemas.android.com/tools";

    /// <summary>Android lint treats every string in this file as not translatable.</summary>
    public const string DoNotTranslateFileName = "donottranslate.xml";

    /// <summary>Returns the tools:ignore value stored in a comment, or null.</summary>
    public static string? GetToolsIgnore(string? comment)
    {
        if (string.IsNullOrEmpty(comment))
        {
            return null;
        }

        var match = ToolsIgnorePattern().Match(comment);
        return match.Success ? match.Groups[1].Value : null;
    }

    /// <summary>Removes the tools:ignore marker from a comment.</summary>
    public static string RemoveToolsIgnore(string comment) => ToolsIgnorePattern().Replace(comment, "");

    /// <summary>Appends a marker to a comment using the " | " separator used by the reader.</summary>
    public static string AppendMarker(string? comment, string marker)
        => string.IsNullOrEmpty(comment) ? marker : $"{comment} | {marker}";

    /// <summary>
    /// True when an entry must not be translated: translatable="false",
    /// tools:ignore="MissingTranslation", or a donottranslate.xml file.
    /// </summary>
    public static bool IsNonTranslatable(ResourceEntry entry, string? fileName = null)
    {
        if (fileName != null && System.IO.Path.GetFileName(fileName)
                .Equals(DoNotTranslateFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var comment = entry.Comment;
        if (string.IsNullOrEmpty(comment))
        {
            return false;
        }

        if (comment.Contains(TranslatableFalse, StringComparison.Ordinal))
        {
            return true;
        }

        var ignore = GetToolsIgnore(comment);
        return ignore != null && ignore
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Any(v => v.Equals("MissingTranslation", StringComparison.OrdinalIgnoreCase) ||
                      v.Equals("all", StringComparison.OrdinalIgnoreCase));
    }

    [GeneratedRegex(@"\[tools:ignore=([^\]]*)\]")]
    private static partial Regex ToolsIgnorePattern();
}
