// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using LocalizationManager.Core.Models;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// How much per-string context is sent. DeepL applies one context to a whole request, so
/// per-string context means one request per string.
/// </summary>
public enum ContextMode
{
    /// <summary>Per-string context for ambiguous texts (short, commented, plural, or listed in the
    /// context file); everything else is batched with the shared file/project context.</summary>
    Auto,

    /// <summary>Per-string context for every text (one request per key).</summary>
    Always,

    /// <summary>Only the shared file/project context (maximum batching).</summary>
    File,

    /// <summary>No context.</summary>
    Off
}

/// <summary>
/// Project context file (lrm-context.json):
/// <code>
/// { "project": "TaskRhythm is a habit tracker. Informal tone.",
///   "keys": { "skip": "Button: skip this onboarding step" } }
/// </code>
/// A file with any other extension is read as plain text (the project description).
/// </summary>
public sealed class TranslationContextFile
{
    /// <summary>Default file name looked up next to lrm.json / in the resource path.</summary>
    public const string DefaultFileName = "lrm-context.json";

    public string? Project { get; init; }

    public Dictionary<string, string> Keys { get; init; } = new(StringComparer.Ordinal);

    public static TranslationContextFile Load(string path)
    {
        var text = File.ReadAllText(path);
        if (!path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return new TranslationContextFile { Project = text.Trim() };
        }

        using var doc = JsonDocument.Parse(text, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        var root = doc.RootElement;
        var keys = new Dictionary<string, string>(StringComparer.Ordinal);
        if (root.TryGetProperty("keys", out var keysElement) && keysElement.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in keysElement.EnumerateObject())
            {
                keys[property.Name] = property.Value.GetString() ?? "";
            }
        }

        return new TranslationContextFile
        {
            Project = root.TryGetProperty("project", out var project) ? project.GetString() : null,
            Keys = keys
        };
    }
}

/// <summary>
/// Builds the context text sent with a translation request.
/// </summary>
public static partial class TranslationContextBuilder
{
    /// <summary>Texts with at most this many words count as ambiguous in <see cref="ContextMode.Auto"/>.</summary>
    public const int ShortTextMaxWords = 4;

    /// <summary>Context shared by all texts of a file.</summary>
    public static string Shared(TranslationContextFile? contextFile, string fileName, string backendName)
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(contextFile?.Project))
        {
            sb.Append(contextFile.Project!.Trim());
            if (!contextFile.Project!.TrimEnd().EndsWith('.')) sb.Append('.');
            sb.Append(' ');
        }

        var kind = backendName.ToLowerInvariant() switch
        {
            "android" => "an Android app",
            "ios" => "an iOS app",
            _ => "an application"
        };
        sb.Append($"User interface text of {kind}, from the resource file \"{fileName}\".");
        return sb.ToString();
    }

    /// <summary>
    /// Context for one string: shared context, key name, developer comment, context file entry.
    /// </summary>
    public static string ForEntry(string shared, ResourceEntry entry, TranslationContextFile? contextFile, bool plural)
    {
        var sb = new StringBuilder(shared);
        sb.Append($" String resource key: \"{entry.Key}\" ({Humanize(entry.Key)}).");

        var comment = UserComment(entry.Comment);
        if (!string.IsNullOrEmpty(comment))
        {
            sb.Append($" Developer note: {comment}");
            if (!comment.EndsWith('.')) sb.Append('.');
        }

        if (contextFile != null && contextFile.Keys.TryGetValue(entry.Key, out var keyContext) && !string.IsNullOrWhiteSpace(keyContext))
        {
            sb.Append(' ').Append(keyContext.Trim());
            if (!keyContext.TrimEnd().EndsWith('.')) sb.Append('.');
        }

        if (plural)
        {
            sb.Append(" This is a quantity string; the number is inserted at the placeholder.");
        }

        return sb.ToString();
    }

    /// <summary>
    /// Whether a text should get its own request with per-string context.
    /// </summary>
    public static bool NeedsOwnContext(ContextMode mode, ResourceEntry entry, string textWithoutPlaceholders,
        TranslationContextFile? contextFile, bool plural)
        => mode switch
        {
            ContextMode.Always => true,
            ContextMode.Auto => plural
                || !string.IsNullOrEmpty(UserComment(entry.Comment))
                || contextFile?.Keys.ContainsKey(entry.Key) == true
                || CountWords(textWithoutPlaceholders) <= ShortTextMaxWords,
            _ => false
        };

    /// <summary>Comment text without LRM's internal markers.</summary>
    public static string? UserComment(string? comment)
    {
        if (string.IsNullOrWhiteSpace(comment))
        {
            return null;
        }

        var cleaned = MarkerPattern().Replace(comment, "");
        cleaned = Regex.Replace(cleaned, @"(\s*\|\s*)+", " | ").Trim(' ', '|');
        return string.IsNullOrWhiteSpace(cleaned) ? null : cleaned;
    }

    /// <summary>"onboarding_skip_button" → "onboarding skip button".</summary>
    public static string Humanize(string key)
    {
        var spaced = Regex.Replace(key, "([a-z0-9])([A-Z])", "$1 $2");
        return Regex.Replace(spaced, @"[_.\-\[\]]+", " ").Trim().ToLowerInvariant();
    }

    private static int CountWords(string text)
        => text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Count(w => w.Any(char.IsLetter));

    [GeneratedRegex(@"\[(translatable=false|tools:ignore=[^\]]*|string-array:[^\]]*)\]")]
    private static partial Regex MarkerPattern();
}
