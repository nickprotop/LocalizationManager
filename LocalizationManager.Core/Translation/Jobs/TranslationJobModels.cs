// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using LocalizationManager.Core.Abstractions;
using LocalizationManager.Core.Models;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// One logical resource file (e.g. values*/strings.xml) with all its language variants.
/// </summary>
public sealed class TranslationResourceSet
{
    /// <summary>Backend that reads/writes this set.</summary>
    public required IResourceBackend Backend { get; init; }

    /// <summary>Display name, also used as translation context (e.g. "strings.xml").</summary>
    public required string Name { get; init; }

    /// <summary>Discovered languages; must contain exactly one default language.</summary>
    public required List<LanguageInfo> Languages { get; init; }

    /// <summary>
    /// Builds the file path for a language that has no file yet in this set, or null if the
    /// backend cannot create one (the language is then skipped for this set).
    /// </summary>
    public Func<string, string?>? TargetPathResolver { get; init; }

    /// <summary>
    /// Creates a set for a backend. Files for languages that do not exist yet are created next to
    /// the source file: values-xx/ (Android), xx.lproj/ (iOS), Base.xx.resx (resx),
    /// Base.xx.json (JSON) or xx.json (i18next, where the source file is named after its language).
    /// </summary>
    public static TranslationResourceSet Create(IResourceBackend backend, List<LanguageInfo> languages)
    {
        var source = languages.First(l => l.IsDefault).FilePath;
        var fileName = System.IO.Path.GetFileName(source);
        var root = System.IO.Path.GetDirectoryName(System.IO.Path.GetDirectoryName(source));

        Func<string, string?>? resolver = backend.Name.ToLowerInvariant() switch
        {
            "android" when root != null => code => System.IO.Path.Combine(
                root, Backends.Android.AndroidCultureMapper.CodeToFolder(code), fileName),
            "ios" when root != null => code => System.IO.Path.Combine(
                root, Backends.iOS.IosCultureMapper.CodeToLproj(code), fileName),
            "resx" => code => System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(source) ?? "",
                $"{languages.First(l => l.IsDefault).BaseName}.{code}.resx"),
            "json" or "i18next" => code => System.IO.Path.Combine(
                System.IO.Path.GetDirectoryName(source) ?? "",
                JsonTargetFileName(System.IO.Path.GetFileNameWithoutExtension(source), languages.First(l => l.IsDefault).BaseName, code)),
            _ => null
        };

        static string JsonTargetFileName(string sourceName, string baseName, string code)
        {
            // strings.json / strings.en.json → strings.it.json; en.json (i18next) → it.json
            var standard = sourceName.Equals(baseName, StringComparison.OrdinalIgnoreCase) ||
                           sourceName.StartsWith(baseName + ".", StringComparison.OrdinalIgnoreCase);
            return standard ? $"{baseName}.{code}.json" : $"{code}.json";
        }

        return new TranslationResourceSet
        {
            Backend = backend,
            Name = fileName,
            Languages = languages,
            TargetPathResolver = resolver
        };
    }
}

/// <summary>
/// Options for a translation run.
/// </summary>
public sealed class TranslationJobOptions
{
    /// <summary>Source language code, or null for auto-detection.</summary>
    public string? SourceLanguage { get; init; }

    /// <summary>Target language codes.</summary>
    public required IReadOnlyList<string> TargetLanguages { get; init; }

    /// <summary>Optional key filter (e.g. from a wildcard pattern).</summary>
    public Func<string, bool>? KeyFilter { get; init; }

    /// <summary>Texts per request (capped by the provider's own limit).</summary>
    public int BatchSize { get; init; } = 50;

    /// <summary>How many target languages are translated at the same time.</summary>
    public int MaxParallelLanguages { get; init; } = 4;

    /// <summary>
    /// Re-translate texts that already have a translation. When false (default), a run only fills
    /// missing texts, so rerunning after an interruption resumes where it stopped.
    /// </summary>
    public bool Overwrite { get; init; }

    /// <summary>Count work only; no API calls, no writes.</summary>
    public bool DryRun { get; init; }

    /// <summary>
    /// Terms (product and feature names) that are kept verbatim: protected like placeholders.
    /// </summary>
    public IReadOnlyList<string>? DoNotTranslateTerms { get; init; }

    /// <summary>
    /// Keys never translated, in any format: names or globs with * and ? (case-insensitive),
    /// e.g. "date_*". Like Android's translatable="false", their target entries are left alone.
    /// </summary>
    public IReadOnlyList<string>? DoNotTranslateKeys { get; init; }

    /// <summary>
    /// Other resource sets whose existing translations are reused: a missing text whose source
    /// text is identical to a source text there takes that set's translation, without a request.
    /// </summary>
    public IReadOnlyList<TranslationResourceSet>? ReuseSources { get; init; }

    /// <summary>
    /// Formality per target language ("less", "more", "default"); key "*" applies to all others.
    /// </summary>
    public IReadOnlyDictionary<string, string>? Formality { get; init; }

    /// <summary>Formality for a target language: exact code, then base code, then "*".</summary>
    public string? GetFormality(string language)
    {
        if (Formality == null || Formality.Count == 0)
        {
            return null;
        }

        var normalized = language.Replace('_', '-');
        var baseCode = normalized.Split('-')[0];
        foreach (var candidate in new[] { language, normalized, baseCode, "*" })
        {
            var match = Formality.FirstOrDefault(kv => kv.Key.Equals(candidate, StringComparison.OrdinalIgnoreCase));
            if (match.Key != null)
            {
                return match.Value;
            }
        }
        return null;
    }

    /// <summary>Provider glossary id per target language (DeepL).</summary>
    public IReadOnlyDictionary<string, string>? GlossaryIds { get; init; }

    /// <summary>How context is attached to requests (default: Auto).</summary>
    public ContextMode ContextMode { get; init; } = ContextMode.Auto;

    /// <summary>Project context and per-key notes (lrm-context.json).</summary>
    public TranslationContextFile? ContextFile { get; init; }

    /// <summary>Create a backup of each target file before its first write.</summary>
    public bool CreateBackups { get; init; } = true;
}

/// <summary>
/// Progress snapshot for one target language.
/// </summary>
public sealed record LanguageProgress(
    string Language,
    int Done,
    int Total,
    long CharactersSent,
    int Requests,
    int Failed,
    TimeSpan Elapsed)
{
    /// <summary>Estimated time remaining, or null before the first batch completes.</summary>
    public TimeSpan? Eta => Done <= 0 || Done >= Total
        ? (Done >= Total ? TimeSpan.Zero : null)
        : TimeSpan.FromTicks(Elapsed.Ticks / Done * (Total - Done));
}

/// <summary>
/// A text that was translated but not written (e.g. placeholders lost).
/// </summary>
public sealed record TranslationFailure(
    string Language,
    string File,
    string Key,
    string? PluralCategory,
    string SourceText,
    string? TranslatedText,
    string Reason);

/// <summary>
/// A text that was written but came back the same as the source (ignoring placeholders and
/// doNotTranslate terms), so it may not have been translated.
/// </summary>
public sealed record PossiblyUntranslatedText(
    string Language,
    string File,
    string Key,
    string? PluralCategory,
    string Text);

/// <summary>
/// Per-language totals of a run.
/// </summary>
public sealed class LanguageSummary
{
    public required string Language { get; init; }
    public int Total { get; set; }
    public int Translated { get; set; }
    public int Skipped { get; set; }
    public int Failed { get; set; }
    public int Requests { get; set; }
    public long Characters { get; set; }
    public int FromCache { get; set; }

    /// <summary>Texts filled from another resource set's translation (see <see cref="TranslationJobOptions.ReuseSources"/>).</summary>
    public int Reused { get; set; }

    /// <summary>
    /// Source texts skipped because they are marked non-translatable. Target entries for them
    /// (deliberate per-language overrides) are never created, changed or removed.
    /// </summary>
    public int NonTranslatable { get; set; }
}

/// <summary>
/// Result of a translation run.
/// </summary>
public sealed class TranslationJobResult
{
    public List<LanguageSummary> Languages { get; } = new();
    public List<TranslationFailure> Failures { get; } = new();

    /// <summary>Written texts that equal the source; worth a look by a translator.</summary>
    public List<PossiblyUntranslatedText> PossiblyUntranslated { get; } = new();
    public List<string> Warnings { get; } = new();
    public List<string> WrittenFiles { get; } = new();
}
