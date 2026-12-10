// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using LocalizationManager.Core.Backends.Android;
using LocalizationManager.Core.Backup;
using LocalizationManager.Core.Models;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// Translates resource sets into several target languages: target languages run in parallel,
/// texts are sent in batches, and progress is reported after every batch.
/// </summary>
public sealed class TranslationJobRunner
{
    private readonly ITranslationProvider _provider;
    private readonly TranslationCache? _cache;
    private readonly object _cacheLock = new();
    private readonly object _resultLock = new();
    private PlaceholderProtector _protector = new();
    private System.Text.RegularExpressions.Regex? _doNotTranslateKeys;

    /// <summary>A "notranslate" word in a key's comment keeps it untranslated (formats without translatable="false").</summary>
    private static readonly System.Text.RegularExpressions.Regex NoTranslateMarker = new(
        @"(?<![\w-])notranslate(?![\w-])",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);
    private List<string>? _warnings;

    public TranslationJobRunner(ITranslationProvider provider, TranslationCache? cache = null)
    {
        _provider = provider;
        _cache = cache;
    }

    private ITranslationProviderFeatures? Features => _provider as ITranslationProviderFeatures;

    /// <summary>
    /// Runs the job. Never throws for individual texts; provider errors that stop a language
    /// (quota, auth, network) are rethrown after the other languages have finished.
    /// </summary>
    public async Task<TranslationJobResult> RunAsync(
        IReadOnlyList<TranslationResourceSet> sets,
        TranslationJobOptions options,
        IProgress<LanguageProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var result = new TranslationJobResult();
        _protector = new PlaceholderProtector(options.DoNotTranslateTerms);
        _doNotTranslateKeys = GlobsToRegex(options.DoNotTranslateKeys);
        _warnings = result.Warnings;

        // Read every source file once
        var sources = new List<(TranslationResourceSet Set, ResourceFile File)>();
        foreach (var set in sets)
        {
            var defaultLanguage = set.Languages.FirstOrDefault(l => l.IsDefault);
            if (defaultLanguage == null)
            {
                result.Warnings.Add($"{set.Name}: no default language file, skipped.");
                continue;
            }

            sources.Add((set, set.Backend.Reader.Read(defaultLanguage)));
        }

        var throttle = new SemaphoreSlim(Math.Max(1, options.MaxParallelLanguages));
        var errors = new List<Exception>();

        var tasks = options.TargetLanguages.Select(async language =>
        {
            await throttle.WaitAsync(cancellationToken);
            try
            {
                await TranslateLanguageAsync(language, sources, options, result, progress, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                lock (errors) { errors.Add(ex); }
            }
            finally
            {
                throttle.Release();
            }
        }).ToList();

        await Task.WhenAll(tasks);
        cancellationToken.ThrowIfCancellationRequested();

        result.Languages.Sort((a, b) => options.TargetLanguages.ToList().IndexOf(a.Language)
            .CompareTo(options.TargetLanguages.ToList().IndexOf(b.Language)));

        if (errors.Count > 0)
        {
            throw errors[0];
        }

        return result;
    }

    private async Task TranslateLanguageAsync(
        string language,
        List<(TranslationResourceSet Set, ResourceFile File)> sources,
        TranslationJobOptions options,
        TranslationJobResult result,
        IProgress<LanguageProgress>? progress,
        CancellationToken cancellationToken)
    {
        var summary = new LanguageSummary { Language = language };
        lock (_resultLock) { result.Languages.Add(summary); }

        // Collect targets and units
        var targets = new List<TargetState>();
        var units = new List<TranslationUnit>();
        var reuse = BuildReuseIndex(options.ReuseSources, language);
        foreach (var (set, sourceFile) in sources)
        {
            var target = OpenTarget(set, sourceFile, language, result);
            if (target == null)
            {
                continue;
            }

            targets.Add(target);
            units.AddRange(BuildUnits(target, options, summary, reuse));
        }

        summary.Total = units.Count;
        var stopwatch = Stopwatch.StartNew();
        var done = 0;
        Report();

        foreach (var batch in BuildBatches(units, options))
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!options.DryRun)
            {
                await TranslateBatchAsync(batch, summary, cancellationToken);
                await RetryFailedAloneAsync(batch, summary, cancellationToken);
                foreach (var unit in batch)
                {
                    ApplyUnit(unit, summary, result);
                }

                // Save after every batch so an interrupted run keeps everything translated so far
                foreach (var target in batch.Select(u => u.Target).Distinct().Where(t => t.Dirty))
                {
                    await SaveAsync(target, options, result);
                }
            }
            else
            {
                var apiUnits = batch.Where(u => u.NeedsApi).ToList();
                summary.Reused += batch.Count(u => u.ReusedText != null);
                summary.Requests += RequestCount(apiUnits.Count);
                summary.Characters += apiUnits.Sum(u => (long)u.Request.SourceText.Length);
            }

            done += batch.Count;
            Report();
        }

        // Targets changed without any translation (e.g. unused plural quantities dropped)
        if (!options.DryRun)
        {
            foreach (var target in targets.Where(t => t.Dirty))
            {
                await SaveAsync(target, options, result);
            }
        }

        void Report() => progress?.Report(new LanguageProgress(
            language, done, units.Count, summary.Characters, summary.Requests, summary.Failed, stopwatch.Elapsed));
    }

    private TargetState? OpenTarget(TranslationResourceSet set, ResourceFile sourceFile, string language, TranslationJobResult result)
    {
        var info = set.Languages.FirstOrDefault(l =>
            !l.IsDefault && l.Code.Equals(language, StringComparison.OrdinalIgnoreCase));

        ResourceFile file;
        if (info != null)
        {
            file = set.Backend.Reader.Read(info);
        }
        else
        {
            var path = set.TargetPathResolver?.Invoke(language);
            if (path == null)
            {
                lock (_resultLock) { result.Warnings.Add($"{set.Name}: no file for language '{language}', skipped."); }
                return null;
            }

            info = new LanguageInfo
            {
                BaseName = sourceFile.Language.BaseName,
                Code = language,
                Name = language,
                IsDefault = false,
                FilePath = path
            };
            file = new ResourceFile { Language = info, Entries = new List<ResourceEntry>() };
        }

        // Writers that support it (.resx) copy the source file's layout into new or empty targets
        file.LayoutTemplatePath ??= sourceFile.Language.FilePath;
        return new TargetState(set, sourceFile, file)
        {
            Quotes = set.Backend.Name.Equals("android", StringComparison.OrdinalIgnoreCase)
                ? TypographicQuotes.Detect(file.Entries.Select(e => e.Value))
                : null
        };
    }

    private IEnumerable<TranslationUnit> BuildUnits(
        TargetState target, TranslationJobOptions options, LanguageSummary summary, IReadOnlyDictionary<string, string> reuse)
    {
        var isPo = target.Set.Backend.Name.Equals("po", StringComparison.OrdinalIgnoreCase);
        var sharedContext = options.ContextMode == ContextMode.Off
            ? null
            : TranslationContextBuilder.Shared(options.ContextFile, target.Set.Name, target.Set.Backend.Name);
        // Providers that send one text per request get full per-string context for free
        var mode = options.ContextMode != ContextMode.Off && Features == null ? ContextMode.Always : options.ContextMode;

        foreach (var entry in target.Source.Entries)
        {
            if (options.KeyFilter != null && !options.KeyFilter(entry.Key))
            {
                continue;
            }

            if (IsNonTranslatable(target, entry))
            {
                summary.NonTranslatable++;
                continue;
            }

            target.ByKey.TryGetValue(entry.Key, out var existing);

            if (entry.IsPlural)
            {
                var forms = GetSourcePluralForms(entry, isPo);
                if (forms.Count == 0)
                {
                    continue;
                }

                var categories = GetTargetPluralCategories(forms, isPo, target.File.Language.Code);
                DropUnusedQuantities(target, existing, categories);
                WarnIfOneCoversZero(target, entry, forms, categories);

                foreach (var category in categories)
                {
                    var sourceText = forms.GetValueOrDefault(category) ?? forms.GetValueOrDefault("other") ?? forms.Values.First();
                    if (string.IsNullOrWhiteSpace(sourceText))
                    {
                        continue;
                    }

                    var current = existing?.PluralForms?.GetValueOrDefault(category);
                    if (!options.Overwrite && !string.IsNullOrWhiteSpace(current))
                    {
                        summary.Skipped++;
                        continue;
                    }

                    yield return CreateUnit(target, entry, category, sourceText);
                }
            }
            else
            {
                var sourceText = isPo ? entry.Key : entry.Value;
                if (string.IsNullOrWhiteSpace(sourceText))
                {
                    continue;
                }

                if (!options.Overwrite && existing != null && !string.IsNullOrWhiteSpace(existing.Value))
                {
                    summary.Skipped++;
                    continue;
                }

                yield return CreateUnit(target, entry, null, sourceText);
            }
        }

        TranslationUnit CreateUnit(TargetState t, ResourceEntry entry, string? category, string sourceText)
        {
            var protect = Features?.SupportsProtectedXml == true;
            var plural = category != null;
            var reused = reuse.GetValueOrDefault(sourceText);
            var context = sharedContext != null &&
                          TranslationContextBuilder.NeedsOwnContext(mode, entry, _protector.StripTokens(sourceText), options.ContextFile, plural)
                ? TranslationContextBuilder.ForEntry(sharedContext, entry, options.ContextFile, plural)
                : sharedContext;
            return new TranslationUnit
            {
                Target = t,
                Source = entry,
                PluralCategory = category,
                SourceText = sourceText,
                ReusedText = reused,
                NeedsApi = reused == null && _protector.HasTranslatableContent(sourceText),
                Request = new TranslationRequest
                {
                    SourceText = protect ? _protector.Protect(sourceText) : sourceText,
                    ProtectedXml = protect,
                    Context = context,
                    Formality = options.GetFormality(t.File.Language.Code),
                    GlossaryId = options.GlossaryIds?.GetValueOrDefault(t.File.Language.Code),
                    SourceLanguage = options.SourceLanguage,
                    TargetLanguage = t.File.Language.Code,
                    TargetLanguageName = t.File.Language.Name
                }
            };
        }
    }

    /// <summary>
    /// Source text → translation into <paramref name="language"/> from the other resource sets.
    /// A source text translated differently in several places takes its most common translation
    /// (the first one on a tie).
    /// </summary>
    private static IReadOnlyDictionary<string, string> BuildReuseIndex(IReadOnlyList<TranslationResourceSet>? sets, string language)
    {
        var candidates = new Dictionary<string, List<(string Text, int Count)>>(StringComparer.Ordinal);
        foreach (var set in sets ?? Array.Empty<TranslationResourceSet>())
        {
            var source = set.Languages.FirstOrDefault(l => l.IsDefault);
            var target = set.Languages.FirstOrDefault(l => !l.IsDefault && SameLanguage(l.Code, language))
                         ?? set.Languages.FirstOrDefault(l => !l.IsDefault && SameBaseLanguage(l.Code, language));
            if (source == null || target == null)
            {
                continue;
            }

            var translated = new Dictionary<string, ResourceEntry>(StringComparer.Ordinal);
            foreach (var entry in set.Backend.Reader.Read(target).Entries)
            {
                translated.TryAdd(entry.Key, entry);
            }

            foreach (var entry in set.Backend.Reader.Read(source).Entries)
            {
                if (!translated.TryGetValue(entry.Key, out var other))
                {
                    continue;
                }

                if (entry.IsPlural && entry.PluralForms != null && other.PluralForms != null)
                {
                    foreach (var (category, text) in entry.PluralForms)
                    {
                        Add(text, other.PluralForms.GetValueOrDefault(category));
                    }
                }
                else if (!entry.IsPlural && !other.IsPlural)
                {
                    Add(entry.Value, other.Value);
                }
            }
        }

        return candidates.ToDictionary(
            c => c.Key,
            c => c.Value.Aggregate((best, next) => next.Count > best.Count ? next : best).Text,
            StringComparer.Ordinal);

        void Add(string? sourceText, string? translation)
        {
            if (string.IsNullOrWhiteSpace(sourceText) || string.IsNullOrWhiteSpace(translation))
            {
                return;
            }

            if (!candidates.TryGetValue(sourceText, out var list))
            {
                candidates[sourceText] = list = new List<(string, int)>();
            }

            var index = list.FindIndex(x => x.Text == translation);
            if (index >= 0)
            {
                list[index] = (translation, list[index].Count + 1);
            }
            else
            {
                list.Add((translation, 1));
            }
        }
    }

    private static bool SameLanguage(string a, string b)
        => a.Replace('_', '-').Equals(b.Replace('_', '-'), StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Android translatable="false" (and donottranslate*.xml), keys matching
    /// <see cref="TranslationJobOptions.DoNotTranslateKeys"/>, and keys whose comment says "notranslate".
    /// </summary>
    private bool IsNonTranslatable(TargetState target, ResourceEntry entry)
        => AndroidMarkers.IsNonTranslatable(entry, target.Source.Language.FilePath) ||
           _doNotTranslateKeys?.IsMatch(entry.Key) == true ||
           entry.Comment != null && NoTranslateMarker.IsMatch(entry.Comment);

    private static System.Text.RegularExpressions.Regex? GlobsToRegex(IReadOnlyList<string>? globs)
    {
        var patterns = globs?.Where(g => !string.IsNullOrWhiteSpace(g))
            .Select(g => System.Text.RegularExpressions.Regex.Escape(g.Trim()).Replace(@"\*", ".*").Replace(@"\?", "."))
            .ToList();
        return patterns is { Count: > 0 }
            ? new System.Text.RegularExpressions.Regex($"^(?:{string.Join("|", patterns)})$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)
            : null;
    }

    /// <summary>
    /// Source plural forms. For PO, msgid is the singular ("one") and msgid_plural the "other" form.
    /// </summary>
    private static Dictionary<string, string> GetSourcePluralForms(ResourceEntry entry, bool isPo)
    {
        var forms = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (isPo && !string.IsNullOrEmpty(entry.SourcePluralText))
        {
            forms["one"] = entry.Key;
            forms["other"] = entry.SourcePluralText;
            foreach (var category in entry.PluralForms?.Keys ?? Enumerable.Empty<string>())
            {
                forms.TryAdd(category, category == "one" ? entry.Key : entry.SourcePluralText);
            }
            return forms;
        }

        foreach (var (category, value) in entry.PluralForms ?? new Dictionary<string, string>())
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                forms[category] = value;
            }
        }
        return forms;
    }

    /// <summary>
    /// The quantities the target language needs (CLDR). Unknown languages keep the source's
    /// quantities; PO keeps its msgid/msgid_plural based forms.
    /// </summary>
    private static List<string> GetTargetPluralCategories(Dictionary<string, string> sourceForms, bool isPo, string targetLanguage)
    {
        var cldr = isPo ? null : PluralRules.GetCategories(targetLanguage);
        var categories = cldr ?? (IEnumerable<string>)sourceForms.Keys;
        return categories
            .OrderBy(c => Array.IndexOf(PluralRules.CategoryOrder, c.ToLowerInvariant()))
            .ToList();
    }

    /// <summary>
    /// Removes quantities the target language does not use (e.g. "few" in German).
    /// </summary>
    private static void DropUnusedQuantities(TargetState target, ResourceEntry? existing, List<string> categories)
    {
        if (existing?.PluralForms == null || PluralRules.GetCategories(target.File.Language.Code) == null)
        {
            return;
        }

        var unused = existing.PluralForms.Keys
            .Where(k => !categories.Contains(k, StringComparer.OrdinalIgnoreCase))
            .ToList();
        foreach (var key in unused)
        {
            existing.PluralForms.Remove(key);
        }

        if (unused.Count > 0)
        {
            target.Dirty = true;
            target.File.IsModified = true;
        }
    }

    /// <summary>
    /// In French (and others) "one" is also used for 0, so a source "one" text without a number
    /// ("One task") would read wrong for zero. Reported as a warning; the text is still translated.
    /// </summary>
    private void WarnIfOneCoversZero(TargetState target, ResourceEntry entry, Dictionary<string, string> forms, List<string> categories)
    {
        var language = target.File.Language.Code;
        if (!categories.Contains("one") || !PluralRules.OneCoversZero(language) ||
            !forms.TryGetValue("one", out var one) || HasNumberPlaceholder(one) ||
            !forms.TryGetValue("other", out var other) || !HasNumberPlaceholder(other))
        {
            return;
        }

        lock (_resultLock)
        {
            _warnings?.Add($"{target.Set.Name} [{language}] {entry.Key}: 'one' is also used for 0 in this language, " +
                           $"but the source 'one' text has no number (\"{one}\").");
        }
    }

    private bool HasNumberPlaceholder(string text)
        => _protector.FindTokens(text).Any(t => t.StartsWith('%') && t != "%%" || t.StartsWith('{') || t.StartsWith("<xliff:g"));

    /// <summary>
    /// Splits units into request batches: units are grouped by request shape (context, flags) so each
    /// batch is a single provider request, and the forms of one plural key stay in the same batch.
    /// </summary>
    private IEnumerable<List<TranslationUnit>> BuildBatches(List<TranslationUnit> units, TranslationJobOptions options)
    {
        var batchSize = Math.Max(1, Math.Min(options.BatchSize, Features?.MaxTextsPerRequest ?? options.BatchSize));

        foreach (var shape in units.GroupBy(u => ShapeKey(u.Request)))
        {
            var current = new List<TranslationUnit>();
            foreach (var keyGroup in shape.GroupBy(u => (u.Target, u.Source.Key)))
            {
                var group = keyGroup.ToList();
                if (current.Count > 0 && current.Count + group.Count > batchSize)
                {
                    yield return current;
                    current = new List<TranslationUnit>();
                }

                current.AddRange(group);
                while (current.Count >= batchSize)
                {
                    yield return current.Take(batchSize).ToList();
                    current = current.Skip(batchSize).ToList();
                }
            }

            if (current.Count > 0)
            {
                yield return current;
            }
        }
    }

    private static string ShapeKey(TranslationRequest r)
        => $"{r.Context}\u0001{r.Formality}\u0001{r.GlossaryId}\u0001{r.ProtectedXml}";

    private int RequestCount(int texts)
    {
        var perRequest = Features?.MaxTextsPerRequest ?? 1;
        return (texts + perRequest - 1) / perRequest;
    }

    private async Task TranslateBatchAsync(List<TranslationUnit> batch, LanguageSummary summary, CancellationToken cancellationToken)
    {
        var misses = new List<TranslationUnit>();
        foreach (var unit in batch.Where(u => u.NeedsApi))
        {
            TranslationResponse? cached = null;
            var hit = false;
            if (_cache != null)
            {
                lock (_cacheLock) { hit = _cache.TryGet(unit.Request, _provider.Name, out cached); }
            }

            if (hit && cached != null)
            {
                unit.RawResult = cached.TranslatedText;
                summary.FromCache++;
            }
            else
            {
                misses.Add(unit);
            }
        }

        if (misses.Count == 0)
        {
            return;
        }

        var responses = await _provider.TranslateBatchAsync(misses.Select(u => u.Request).ToList(), cancellationToken);
        summary.Requests += RequestCount(misses.Count);
        summary.Characters += misses.Sum(u => (long)u.Request.SourceText.Length);

        for (var i = 0; i < misses.Count; i++)
        {
            misses[i].RawResult = responses[i].TranslatedText;
            misses[i].Response = responses[i];
        }
    }

    /// <summary>
    /// Texts whose translation lost or changed a placeholder or protected term are sent once more,
    /// each in a request of its own (DeepL drops ignored tags more often in larger batches), with
    /// the spaces next to each placeholder inside its tag so no word can be glued onto it.
    /// </summary>
    private async Task RetryFailedAloneAsync(List<TranslationUnit> batch, LanguageSummary summary, CancellationToken cancellationToken)
    {
        foreach (var unit in batch.Where(u => u.NeedsApi && u.RawResult != null))
        {
            if (Evaluate(unit).Problem == null)
            {
                continue;
            }

            if (unit.Request.ProtectedXml)
            {
                unit.Request = WithText(unit.Request, _protector.Protect(unit.SourceText, padPlaceholders: true));
            }

            var response = (await _provider.TranslateBatchAsync(new[] { unit.Request }, cancellationToken))[0];
            summary.Requests++;
            summary.Characters += unit.Request.SourceText.Length;
            unit.RawResult = response.TranslatedText;
            unit.Response = response;
        }
    }

    private static TranslationRequest WithText(TranslationRequest r, string text) => new()
    {
        SourceText = text,
        SourceLanguage = r.SourceLanguage,
        SourceLanguageName = r.SourceLanguageName,
        TargetLanguage = r.TargetLanguage,
        TargetLanguageName = r.TargetLanguageName,
        Context = r.Context,
        Formality = r.Formality,
        GlossaryId = r.GlossaryId,
        ProtectedXml = r.ProtectedXml
    };

    /// <summary>The restored translation of a unit and, if it cannot be written, why.</summary>
    private (string? Text, string? Problem) Evaluate(TranslationUnit unit)
    {
        if (unit.ReusedText != null)
        {
            return (unit.ReusedText, _protector.Verify(unit.SourceText, unit.ReusedText));
        }

        if (!unit.NeedsApi)
        {
            // Only placeholders / numbers / punctuation: keep the source as is
            return (unit.SourceText, null);
        }

        var text = unit.Request.ProtectedXml ? _protector.Restore(unit.RawResult!) : unit.RawResult;
        var problem = text == null
            ? "markup around protected placeholders was changed by the provider"
            : _protector.Verify(unit.SourceText, text);
        return (text, problem);
    }

    private void ApplyUnit(TranslationUnit unit, LanguageSummary summary, TranslationJobResult result)
    {
        if (unit.NeedsApi && unit.RawResult == null)
        {
            return;
        }

        var (text, problem) = Evaluate(unit);
        if (problem != null)
        {
            summary.Failed++;
            lock (_resultLock)
            {
                result.Failures.Add(new TranslationFailure(
                    unit.Target.File.Language.Code,
                    unit.Target.Set.Name,
                    unit.Source.Key,
                    unit.PluralCategory,
                    unit.SourceText,
                    text ?? unit.RawResult,
                    problem));
            }
            return;
        }

        // Only verified translations are cached, so a rerun does not reuse a broken one
        if (unit.Response != null && _cache != null)
        {
            lock (_cacheLock) { _cache.Store(unit.Request, unit.Response); }
        }

        if (unit.NeedsApi)
        {
            text = WhitespaceRestorer.Restore(unit.SourceText, text!, _protector);
        }

        var target = unit.Target;
        if (target.Quotes != null)
        {
            text = _protector.TransformText(text!, target.Quotes.Begin().Convert);
        }

        if (unit.NeedsApi && LooksUntranslated(unit, text!))
        {
            lock (_resultLock)
            {
                result.PossiblyUntranslated.Add(new PossiblyUntranslatedText(
                    target.File.Language.Code, target.Set.Name, unit.Source.Key, unit.PluralCategory, text!));
            }
        }

        var entry = GetOrCreateTargetEntry(target, unit.Source);

        if (unit.PluralCategory != null)
        {
            entry.IsPlural = true;
            entry.PluralForms ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            entry.PluralForms[unit.PluralCategory] = text!;
            entry.Value = entry.PluralForms.GetValueOrDefault("other") ?? entry.PluralForms.Values.First();
            entry.SourcePluralText = unit.Source.SourcePluralText;
        }
        else
        {
            entry.Value = text;
        }

        // Android: a source written as "…" (to keep its spaces) is written the same way
        entry.QuotedValue |= unit.Source.QuotedValue;

        target.Dirty = true;
        target.File.IsModified = true;
        summary.Translated++;
        if (unit.ReusedText != null)
        {
            summary.Reused++;
        }
    }

    /// <summary>
    /// Returns the target entry for a source entry, inserting new entries in source order.
    /// </summary>
    private static ResourceEntry GetOrCreateTargetEntry(TargetState target, ResourceEntry source)
    {
        if (target.ByKey.TryGetValue(source.Key, out var existing))
        {
            return existing;
        }

        var entry = new ResourceEntry
        {
            Key = source.Key,
            // Lint suppressions (tools:ignore) apply to the source file, not to translations
            Comment = source.Comment == null ? null : NullIfEmpty(AndroidMarkers.RemoveToolsIgnore(source.Comment).Trim().TrimEnd('|').Trim()),
            IsPlural = source.IsPlural,
            SourcePluralText = source.SourcePluralText
        };

        // Insert after the closest preceding source key that already exists in the target
        var insertAt = target.File.Entries.Count;
        var sourceIndex = target.Source.Entries.IndexOf(source);
        for (var i = sourceIndex - 1; i >= 0; i--)
        {
            if (target.ByKey.TryGetValue(target.Source.Entries[i].Key, out var previous))
            {
                insertAt = target.File.Entries.IndexOf(previous) + 1;
                break;
            }
        }

        target.File.Entries.Insert(insertAt, entry);
        target.ByKey[entry.Key] = entry;
        return entry;
    }

    /// <summary>
    /// True when the translation equals the source apart from placeholders, protected terms, case
    /// and spacing, and the source has more than one character of text.
    /// </summary>
    private bool LooksUntranslated(TranslationUnit unit, string translation)
    {
        var source = Normalize(unit.SourceText);
        if (source.Length <= 1 || SameBaseLanguage(unit.Request.SourceLanguage, unit.Request.TargetLanguage))
        {
            return false;
        }
        return source.Equals(Normalize(translation), StringComparison.OrdinalIgnoreCase);

        string Normalize(string text) => string.Join(' ',
            _protector.StripTokens(text).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    private static bool SameBaseLanguage(string? a, string b)
        => a != null && a.Split('-', '_')[0].Equals(b.Split('-', '_')[0], StringComparison.OrdinalIgnoreCase);

    private static string? NullIfEmpty(string value) => value.Length == 0 ? null : value;

    private async Task SaveAsync(TargetState target, TranslationJobOptions options, TranslationJobResult result)
    {
        var path = target.File.Language.FilePath;

        if (options.CreateBackups && !target.BackedUp && File.Exists(path))
        {
            var backupManager = new BackupVersionManager(10);
            var basePath = Path.GetDirectoryName(path) ?? Environment.CurrentDirectory;
            await backupManager.CreateBackupAsync(path, "translate", basePath);
        }
        target.BackedUp = true;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        target.Set.Backend.Writer.Write(target.File);
        target.Dirty = false;

        lock (_resultLock)
        {
            if (!result.WrittenFiles.Contains(path))
            {
                result.WrittenFiles.Add(path);
            }
        }
    }

    internal sealed class TargetState
    {
        public TargetState(TranslationResourceSet set, ResourceFile source, ResourceFile file)
        {
            Set = set;
            Source = source;
            File = file;
            ByKey = new Dictionary<string, ResourceEntry>();
            foreach (var entry in file.Entries)
            {
                ByKey.TryAdd(entry.Key, entry);
            }
        }

        public TranslationResourceSet Set { get; }
        public ResourceFile Source { get; }
        public ResourceFile File { get; }
        public Dictionary<string, ResourceEntry> ByKey { get; }
        public bool Dirty { get; set; }
        public bool BackedUp { get; set; }

        /// <summary>Typographic quotes used in the target file (Android), or null.</summary>
        public TypographicQuotes? Quotes { get; init; }
    }

    internal sealed class TranslationUnit
    {
        public required TargetState Target { get; init; }
        public required ResourceEntry Source { get; init; }
        public string? PluralCategory { get; init; }
        public required string SourceText { get; init; }
        public required TranslationRequest Request { get; set; }
        public bool NeedsApi { get; init; } = true;

        /// <summary>Another resource set's translation of the identical source text, used instead of a request.</summary>
        public string? ReusedText { get; init; }
        public string? RawResult { get; set; }

        /// <summary>The provider response (not from the cache), stored once verified.</summary>
        public TranslationResponse? Response { get; set; }
    }
}
