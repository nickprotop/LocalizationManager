// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// Project glossary (lrm-glossary.json):
/// <code>
/// {
///   "doNotTranslate": ["TaskRhythm", "Focus Mode"],
///   "terms": {
///     "de": { "habit": "Gewohnheit", "streak": "Serie" },
///     "el": { "habit": "συνήθεια" }
///   }
/// }
/// </code>
/// doNotTranslate terms are kept verbatim for every language (protected like placeholders);
/// terms become a DeepL glossary per language pair (source language → key).
/// </summary>
public sealed class GlossaryFile
{
    /// <summary>Default file name looked up next to lrm.json / in the resource path.</summary>
    public const string DefaultFileName = "lrm-glossary.json";

    public List<string> DoNotTranslate { get; init; } = new();

    /// <summary>Target language → (source term → target term).</summary>
    public Dictionary<string, Dictionary<string, string>> Terms { get; init; } = new(StringComparer.OrdinalIgnoreCase);

    public static GlossaryFile Load(string path)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        var root = doc.RootElement;
        var file = new GlossaryFile();

        if (root.TryGetProperty("doNotTranslate", out var dnt) && dnt.ValueKind == JsonValueKind.Array)
        {
            file.DoNotTranslate.AddRange(dnt.EnumerateArray()
                .Select(e => e.GetString())
                .Where(s => !string.IsNullOrWhiteSpace(s))
                .Select(s => s!.Trim()));
        }

        if (root.TryGetProperty("terms", out var terms) && terms.ValueKind == JsonValueKind.Object)
        {
            foreach (var language in terms.EnumerateObject())
            {
                var entries = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var entry in language.Value.EnumerateObject())
                {
                    var source = entry.Name.Trim();
                    var target = entry.Value.GetString()?.Trim();
                    if (source.Length == 0 || string.IsNullOrEmpty(target))
                    {
                        throw new InvalidDataException($"Glossary '{path}': empty term in '{language.Name}'.");
                    }
                    if (source.IndexOfAny(new[] { '\t', '\n', '\r' }) >= 0 || target.IndexOfAny(new[] { '\t', '\n', '\r' }) >= 0)
                    {
                        throw new InvalidDataException($"Glossary '{path}': terms must not contain tabs or line breaks ('{source}').");
                    }
                    entries[source] = target;
                }
                if (entries.Count > 0)
                {
                    file.Terms[language.Name] = entries;
                }
            }
        }

        return file;
    }

    /// <summary>Terms for a target language: exact code, then base code.</summary>
    public IReadOnlyDictionary<string, string>? GetTerms(string targetLanguage)
    {
        if (Terms.TryGetValue(targetLanguage, out var exact))
        {
            return exact;
        }

        var baseCode = targetLanguage.Replace('_', '-').Split('-')[0];
        return Terms.TryGetValue(baseCode, out var byBase) ? byBase : null;
    }

    /// <summary>
    /// Stable glossary name for a pair and its content. DeepL glossaries cannot be edited, so a
    /// changed term list gets a new name (and a new glossary); an unchanged one is reused.
    /// </summary>
    public static string GlossaryName(string sourceLanguage, string targetLanguage, IReadOnlyDictionary<string, string> terms)
    {
        var canonical = string.Join("\n", terms.OrderBy(t => t.Key, StringComparer.Ordinal).Select(t => $"{t.Key}\t{t.Value}"));
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))[..12].ToLowerInvariant();
        return $"lrm-{sourceLanguage.ToLowerInvariant()}-{targetLanguage.ToLowerInvariant()}-{hash}";
    }
}
