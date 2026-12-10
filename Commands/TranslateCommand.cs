// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LocalizationManager.Core.Configuration;
using LocalizationManager.Core.Models;
using LocalizationManager.Core.Enums;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LocalizationManager.Commands;

/// <summary>
/// Command to translate resource keys using translation providers.
/// </summary>
public class TranslateCommand : AsyncCommand<TranslateCommand.Settings>
{
    /// <summary>
    /// Test hook: replaces provider creation (e.g. with a DeepL provider pointed at a fake server).
    /// </summary>
    internal static Func<string, ConfigurationModel?, ITranslationProvider>? ProviderFactoryOverride { get; set; }

    public class Settings : BaseFormattableCommandSettings
    {
        [CommandArgument(0, "[KEY]")]
        [Description("The resource key pattern to translate (supports wildcards)")]
        public string? KeyPattern { get; set; }

        [CommandOption("--provider <PROVIDER>")]
        [Description("Translation provider (deepl, google, azuretranslator, libretranslate, openai, claude, azureopenai, ollama, lingva, mymemory). Default from config")]
        public string? Provider { get; set; }

        [CommandOption("--source-language <LANG>")]
        [Description("Source language code (e.g., 'en', 'fr', or 'default'). Defaults to default language file (auto-detect).")]
        public string? SourceLanguage { get; set; }

        [CommandOption("--target-languages <LANGS>")]
        [Description("Target language codes, comma-separated (e.g., 'fr,de,es')")]
        public string? TargetLanguages { get; set; }

        [CommandOption("--only-missing")]
        [Description("Only translate missing or empty texts (this is the default; kept for compatibility)")]
        public bool OnlyMissing { get; set; }

        [CommandOption("--overwrite")]
        [Description("Re-translate texts that already have a translation")]
        public bool Overwrite { get; set; }

        [CommandOption("--dry-run")]
        [Description("Count texts, characters and requests per language without calling the API or saving")]
        public bool DryRun { get; set; }

        [CommandOption("--no-cache")]
        [Description("Disable translation cache")]
        public bool NoCache { get; set; }

        [CommandOption("--batch-size <SIZE>")]
        [Description("Texts per request (default: 50 or Translation.BatchSize; DeepL maximum is 50)")]
        public int? BatchSize { get; set; }

        [CommandOption("--parallel <N>")]
        [Description("Target languages translated at the same time (default: 4 or Translation.MaxParallelLanguages)")]
        public int? Parallel { get; set; }

        [CommandOption("--files <PATTERNS>")]
        [Description("Android/iOS: resource files to translate, comma-separated names or globs (e.g. 'strings.xml,plurals.xml', '*.xml', 'all'). Default: the configured base file")]
        public string? Files { get; set; }

        [CommandOption("--formality <VALUE>")]
        [Description("Formality for all target languages: less, more, default (DeepL). Overrides Translation.Formality")]
        public string? Formality { get; set; }

        [CommandOption("--context-mode <MODE>")]
        [Description("Context sent with requests: auto (default), always, file, off")]
        public string? ContextMode { get; set; }

        [CommandOption("--context-file <PATH>")]
        [Description("Project context file (default: lrm-context.json next to lrm.json or in the resource path)")]
        public string? ContextFile { get; set; }

        [CommandOption("--glossary-file <PATH>")]
        [Description("Glossary file with doNotTranslate terms and per-language terms (default: lrm-glossary.json next to lrm.json or in the resource path)")]
        public string? GlossaryFile { get; set; }

        [CommandOption("--no-backup")]
        [Description("Skip creating backups before translating")]
        public bool NoBackup { get; set; }

        [CommandOption("--reuse-from <PATH>")]
        [Description("Another resource folder (any format, e.g. a web app's .resx next to an Android app): missing texts whose source text is identical there take its existing translation instead of a request. Repeatable")]
        public string[]? ReuseFrom { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken = default)
    {
        var json = settings.GetOutputFormat() == OutputFormat.Json;
        string? apiKeyForRedaction = null;

        try
        {
            settings.LoadConfiguration();
            var config = settings.LoadedConfiguration;

            List<TranslationResourceSet> sets;
            List<LanguageInfo> languages;
            if (!string.IsNullOrWhiteSpace(settings.Files))
            {
                var backendName = settings.Backend ?? config?.ResourceFormat ?? DetectMultiFileBackend(settings);
                sets = ResourceSetDiscovery.Discover(backendName, settings.GetResourcePath(), settings.Files, config?.DefaultLanguageCode);
                if (sets.Count == 0)
                {
                    AnsiConsole.MarkupLine($"[red]Error:[/] No resource files match '{Markup.Escape(settings.Files)}'.");
                    return 1;
                }
                languages = sets.SelectMany(s => s.Languages).ToList();
            }
            else
            {
                languages = settings.DiscoverLanguages();
                if (languages.Count == 0)
                {
                    AnsiConsole.MarkupLine("[red]Error:[/] No resource files found.");
                    return 1;
                }

                if (!languages.Any(f => f.IsDefault))
                {
                    AnsiConsole.MarkupLine("[red]Error:[/] No default resource file found.");
                    return 1;
                }

                sets = new List<TranslationResourceSet> { TranslationResourceSet.Create(settings.GetBackend(), languages) };
            }

            if (settings.OnlyMissing && settings.Overwrite)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] --only-missing and --overwrite cannot be combined.");
                return 1;
            }

            var targetLanguages = DetermineTargetLanguages(settings, languages);
            if (targetLanguages.Count == 0)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] No target languages specified.");
                AnsiConsole.MarkupLine("Use: [cyan]--target-languages fr,de,es[/]");
                return 1;
            }

            var sourceLanguage = DetermineSourceLanguage(settings);

            var providerName = settings.Provider ?? config?.Translation?.DefaultProvider ?? "google";
            var provider = ProviderFactoryOverride?.Invoke(providerName, config)
                ?? TranslationProviderFactory.Create(providerName, config);
            apiKeyForRedaction = ApiKeyResolver.GetApiKey(providerName, config);

            if (!settings.DryRun && !provider.IsConfigured())
            {
                ShowProviderNotConfiguredError(providerName);
                return 1;
            }

            var glossary = LoadGlossaryFile(settings);
            var glossaryWarnings = new List<string>();
            var glossaryIds = await PrepareGlossariesAsync(
                glossary, provider, sourceLanguage, targetLanguages, settings.DryRun, glossaryWarnings, cancellationToken);

            var options = new TranslationJobOptions
            {
                SourceLanguage = sourceLanguage,
                TargetLanguages = targetLanguages,
                KeyFilter = BuildKeyFilter(settings.KeyPattern),
                BatchSize = settings.BatchSize ?? config?.Translation?.BatchSize ?? 50,
                MaxParallelLanguages = settings.Parallel ?? config?.Translation?.MaxParallelLanguages ?? 4,
                Overwrite = settings.Overwrite,
                DryRun = settings.DryRun,
                CreateBackups = !settings.NoBackup,
                Formality = ResolveFormality(settings.Formality, config?.Translation?.Formality),
                ContextMode = ParseContextMode(settings.ContextMode ?? config?.Translation?.ContextMode),
                ContextFile = LoadContextFile(settings),
                DoNotTranslateTerms = glossary?.DoNotTranslate,
                DoNotTranslateKeys = config?.Translation?.DoNotTranslateKeys,
                ReuseSources = LoadReuseSources(settings.ReuseFrom, config?.DefaultLanguageCode),
                GlossaryIds = glossaryIds
            };

            using var cache = settings.NoCache || settings.DryRun ? null : new TranslationCache();
            var runner = new TranslationJobRunner(provider, cache);

            var result = await RunWithProgressAsync(runner, sets, options, json, cancellationToken);
            result.Warnings.InsertRange(0, glossaryWarnings);

            if (json)
            {
                PrintJson(result, settings.DryRun);
            }
            else
            {
                PrintSummary(result, settings.DryRun);
            }

            return result.Failures.Count > 0 ? 1 : 0;
        }
        catch (TranslationException ex)
        {
            AnsiConsole.MarkupLine($"[red]Translation Error:[/] {Markup.Escape(SecretRedactor.Redact(ex.Message, apiKeyForRedaction))}");
            if (ex.IsRetryable)
            {
                AnsiConsole.MarkupLine("[yellow]This error may be temporary. Please try again.[/]");
            }
            return 1;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(SecretRedactor.Redact(ex.Message, apiKeyForRedaction))}");
            return 1;
        }
    }

    private static async Task<TranslationJobResult> RunWithProgressAsync(
        TranslationJobRunner runner,
        List<TranslationResourceSet> sets,
        TranslationJobOptions options,
        bool json,
        CancellationToken cancellationToken)
    {
        // Machine-readable output: no progress at all on stdout
        if (json)
        {
            return await runner.RunAsync(sets, options, null, cancellationToken);
        }

        // Plain line-based progress when output is redirected (CI, pipes, logs)
        if (!AnsiConsole.Profile.Capabilities.Interactive || Console.IsOutputRedirected)
        {
            var lastLine = new Dictionary<string, DateTime>();
            var progress = new SynchronousProgress<LanguageProgress>(p =>
            {
                var now = DateTime.UtcNow;
                if (p.Done < p.Total && lastLine.TryGetValue(p.Language, out var last) && now - last < TimeSpan.FromSeconds(2))
                {
                    return;
                }
                lastLine[p.Language] = now;
                Console.Error.WriteLine($"[{p.Language}] {FormatProgress(p)}");
            });
            return await runner.RunAsync(sets, options, progress, cancellationToken);
        }

        TranslationJobResult? result = null;
        await AnsiConsole.Progress()
            .AutoClear(false)
            .HideCompleted(false)
            .Columns(new ProgressColumn[]
            {
                new TaskDescriptionColumn { Alignment = Justify.Left },
                new ProgressBarColumn(),
                new PercentageColumn()
            })
            .StartAsync(async ctx =>
            {
                var tasks = options.TargetLanguages.ToDictionary(
                    l => l,
                    l => ctx.AddTask(Markup.Escape($"{l,-6} waiting"), maxValue: 1));

                var progress = new SynchronousProgress<LanguageProgress>(p =>
                {
                    if (!tasks.TryGetValue(p.Language, out var task))
                    {
                        return;
                    }
                    task.MaxValue = Math.Max(1, p.Total);
                    task.Value = p.Total == 0 ? 1 : p.Done;
                    task.Description = Markup.Escape($"{p.Language,-6} {FormatProgress(p)}");
                });

                result = await runner.RunAsync(sets, options, progress, cancellationToken);
            });

        return result!;
    }

    /// <summary>
    /// "120/846 texts · 12,345 chars · 3 req · ETA 0:35".
    /// </summary>
    internal static string FormatProgress(LanguageProgress p)
    {
        var eta = p.Eta.HasValue ? $"ETA {p.Eta.Value:m\\:ss}" : "ETA --:--";
        var failed = p.Failed > 0 ? $" · {p.Failed} failed" : "";
        return string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{p.Done}/{p.Total} texts · {p.CharactersSent:N0} chars · {p.Requests} req · {eta}{failed}");
    }

    private static void PrintSummary(TranslationJobResult result, bool dryRun)
    {
        foreach (var warning in result.Warnings)
        {
            AnsiConsole.MarkupLine($"[yellow]Warning:[/] {Markup.Escape(warning)}");
        }

        var table = new Table().Border(TableBorder.Rounded);
        table.AddColumn("Language");
        table.AddColumn(new TableColumn(dryRun ? "To translate" : "Translated").RightAligned());
        table.AddColumn(new TableColumn("Skipped (done)").RightAligned());
        table.AddColumn(new TableColumn("Failed").RightAligned());
        table.AddColumn(new TableColumn("Requests").RightAligned());
        table.AddColumn(new TableColumn("Characters").RightAligned());

        foreach (var s in result.Languages)
        {
            table.AddRow(
                s.Language,
                (dryRun ? s.Total : s.Translated).ToString("N0"),
                s.Skipped.ToString("N0"),
                s.Failed > 0 ? $"[red]{s.Failed}[/]" : "0",
                s.Requests.ToString("N0"),
                s.Characters.ToString("N0"));
        }

        AnsiConsole.Write(table);

        var reused = result.Languages.Sum(s => s.Reused);
        if (reused > 0)
        {
            AnsiConsole.MarkupLine($"{reused:N0} text(s) {(dryRun ? "would be" : "were")} reused from --reuse-from (no characters sent).");
        }

        if (result.Failures.Count > 0)
        {
            AnsiConsole.MarkupLine($"[red]{result.Failures.Count} text(s) were not written:[/]");
            foreach (var f in result.Failures)
            {
                AnsiConsole.MarkupLine($"  [cyan]{Markup.Escape(f.Language)}[/] {Markup.Escape(f.File)} {FormatKey(f.Key, f.PluralCategory)}: {Markup.Escape(f.Reason)}");
            }
        }

        if (result.PossiblyUntranslated.Count > 0)
        {
            AnsiConsole.MarkupLine($"[yellow]{result.PossiblyUntranslated.Count} text(s) possibly untranslated[/] (same as the source; written, check them):");
            foreach (var p in result.PossiblyUntranslated)
            {
                AnsiConsole.MarkupLine($"  [cyan]{Markup.Escape(p.Language)}[/] {Markup.Escape(p.File)} {FormatKey(p.Key, p.PluralCategory)}: \"{Markup.Escape(p.Text)}\"");
            }
        }

        if (dryRun)
        {
            AnsiConsole.MarkupLine("[yellow]Dry run: no API calls were made and nothing was saved.[/]");
        }
        else if (result.Failures.Count == 0)
        {
            AnsiConsole.MarkupLine("[green]✓ Translation completed successfully.[/]");
        }
    }

    private static string FormatKey(string key, string? pluralCategory)
        => Markup.Escape(pluralCategory != null ? $"{key} [{pluralCategory}]" : key);

    private static void PrintJson(TranslationJobResult result, bool dryRun)
    {
        var payload = new
        {
            dryRun,
            languages = result.Languages.Select(s => new
            {
                language = s.Language,
                total = s.Total,
                translated = s.Translated,
                skipped = s.Skipped,
                failed = s.Failed,
                requests = s.Requests,
                characters = s.Characters,
                fromCache = s.FromCache,
                reused = s.Reused
            }),
            failures = result.Failures.Select(f => new
            {
                language = f.Language,
                file = f.File,
                key = f.Key,
                pluralCategory = f.PluralCategory,
                source = f.SourceText,
                translation = f.TranslatedText,
                reason = f.Reason
            }),
            possiblyUntranslated = result.PossiblyUntranslated.Select(p => new
            {
                language = p.Language,
                file = p.File,
                key = p.Key,
                pluralCategory = p.PluralCategory,
                text = p.Text
            }),
            warnings = result.Warnings,
            writtenFiles = result.WrittenFiles
        };

        Console.WriteLine(JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }

    /// <summary>
    /// CLI --formality applies to every language; otherwise the per-language config is used.
    /// Values are validated up front so a typo fails before any request is sent.
    /// </summary>
    internal static IReadOnlyDictionary<string, string>? ResolveFormality(string? cli, Dictionary<string, string>? configured)
    {
        var map = !string.IsNullOrWhiteSpace(cli)
            ? new Dictionary<string, string> { ["*"] = cli }
            : configured;

        foreach (var value in map?.Values ?? Enumerable.Empty<string>())
        {
            Core.Translation.Providers.DeepLProvider.ParseFormality(value);
        }

        return map;
    }

    /// <summary>
    /// Auto-detection for --files: an Android res tree (also below a module or project root) or iOS .lproj folders.
    /// </summary>
    private static string DetectMultiFileBackend(Settings settings)
    {
        var path = settings.GetResourcePath();
        var res = ResourceSetDiscovery.ResolveAndroidResPath(path);
        if (System.IO.Directory.Exists(res) && System.IO.Directory.GetDirectories(res, "values*").Length > 0)
        {
            return "android";
        }

        if (System.IO.Directory.Exists(path) && System.IO.Directory.GetDirectories(path, "*.lproj").Length > 0)
        {
            return "ios";
        }

        throw new NotSupportedException("--files needs an Android res/ folder or iOS .lproj folders (use --backend to choose).");
    }

    internal static ContextMode ParseContextMode(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return Core.Translation.Jobs.ContextMode.Auto;
        }

        return Enum.TryParse<ContextMode>(value, ignoreCase: true, out var mode)
            ? mode
            : throw new ArgumentException($"Unknown context mode '{value}'. Use auto, always, file or off.");
    }

    private static GlossaryFile? LoadGlossaryFile(Settings settings)
    {
        var path = ResolveProjectFile(settings, settings.GlossaryFile ?? settings.LoadedConfiguration?.Translation?.GlossaryFile,
            GlossaryFile.DefaultFileName);
        return path == null ? null : GlossaryFile.Load(path);
    }

    /// <summary>
    /// Creates (or reuses) a DeepL glossary for every target language that has terms.
    /// Glossaries need an explicit source language; other providers ignore glossaries.
    /// </summary>
    internal static async Task<Dictionary<string, string>?> PrepareGlossariesAsync(
        GlossaryFile? glossary,
        ITranslationProvider provider,
        string? sourceLanguage,
        IReadOnlyList<string> targetLanguages,
        bool dryRun,
        List<string> warnings,
        CancellationToken cancellationToken)
    {
        if (glossary == null || glossary.Terms.Count == 0)
        {
            return null;
        }

        if (provider is not Core.Translation.Providers.DeepLProvider deepl)
        {
            warnings.Add($"Glossary terms are only used with DeepL; provider '{provider.Name}' ignores them (doNotTranslate still applies).");
            return null;
        }

        if (string.IsNullOrWhiteSpace(sourceLanguage))
        {
            warnings.Add("Glossary terms need a source language: set --source-language or DefaultLanguageCode in lrm.json.");
            return null;
        }

        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in targetLanguages)
        {
            var terms = glossary.GetTerms(target);
            if (terms == null)
            {
                continue;
            }

            if (dryRun)
            {
                warnings.Add($"Dry run: would use a DeepL glossary with {terms.Count} term(s) for {sourceLanguage} → {target}.");
                continue;
            }

            try
            {
                var name = GlossaryFile.GlossaryName(sourceLanguage, target, terms);
                ids[target] = await deepl.EnsureGlossaryAsync(name, sourceLanguage, target, terms, cancellationToken);
            }
            catch (TranslationException ex)
            {
                warnings.Add($"No glossary for {sourceLanguage} → {target}: {ex.Message}");
            }
        }

        return ids;
    }

    /// <summary>
    /// Resource sets to reuse translations from: the format of each folder is detected; Android
    /// and iOS folders contribute every file.
    /// </summary>
    internal static List<TranslationResourceSet>? LoadReuseSources(string[]? paths, string? defaultLanguageCode)
    {
        if (paths == null || paths.Length == 0)
        {
            return null;
        }

        var sets = new List<TranslationResourceSet>();
        foreach (var path in paths)
        {
            var full = System.IO.Path.GetFullPath(path);
            if (!System.IO.Directory.Exists(full))
            {
                throw new System.IO.DirectoryNotFoundException($"--reuse-from: folder not found: {path}");
            }

            var backend = new Core.Backends.ResourceBackendFactory().ResolveFromPath(full);
            if (ResourceSetDiscovery.SupportsMultipleFiles(backend.Name))
            {
                sets.AddRange(ResourceSetDiscovery.Discover(backend.Name, full, "*", defaultLanguageCode));
            }
            else
            {
                var languages = backend.Discovery.DiscoverLanguages(full);
                if (languages.Any(l => l.IsDefault))
                {
                    sets.Add(TranslationResourceSet.Create(backend, languages));
                }
            }
        }
        return sets;
    }

    private static TranslationContextFile? LoadContextFile(Settings settings)
    {
        var path = ResolveProjectFile(settings, settings.ContextFile ?? settings.LoadedConfiguration?.Translation?.ContextFile,
            TranslationContextFile.DefaultFileName);
        return path == null ? null : TranslationContextFile.Load(path);
    }

    /// <summary>
    /// Resolves a project file: an explicit path (relative to lrm.json's folder, then the current
    /// directory) must exist; otherwise the default name is looked up next to lrm.json and in the
    /// resource path.
    /// </summary>
    internal static string? ResolveProjectFile(BaseCommandSettings settings, string? configured, string defaultName)
    {
        var configDir = settings.LoadedConfigurationPath != null
            ? System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(settings.LoadedConfigurationPath))
            : null;

        if (!string.IsNullOrWhiteSpace(configured))
        {
            var candidates = System.IO.Path.IsPathRooted(configured)
                ? new[] { configured }
                : new[] { configDir != null ? System.IO.Path.Combine(configDir, configured) : null, System.IO.Path.GetFullPath(configured) };
            return candidates.FirstOrDefault(c => c != null && System.IO.File.Exists(c))
                ?? throw new System.IO.FileNotFoundException($"File not found: {configured}");
        }

        return new[] { configDir, settings.GetResourcePath() }
            .Where(d => d != null)
            .Select(d => System.IO.Path.Combine(d!, defaultName))
            .FirstOrDefault(System.IO.File.Exists);
    }

    internal static Func<string, bool>? BuildKeyFilter(string? pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern) || pattern == "*")
        {
            return null;
        }

        var regex = new System.Text.RegularExpressions.Regex(
            "^" + System.Text.RegularExpressions.Regex.Escape(pattern).Replace("\\*", ".*") + "$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);

        return key => regex.IsMatch(key);
    }

    private static List<string> DetermineTargetLanguages(Settings settings, List<LanguageInfo> resourceFiles)
    {
        if (!string.IsNullOrWhiteSpace(settings.TargetLanguages))
        {
            return settings.TargetLanguages
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .ToList();
        }

        // If not specified, use all non-default languages
        return resourceFiles
            .Where(f => !f.IsDefault)
            .Select(f => f.Code)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string? DetermineSourceLanguage(Settings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.SourceLanguage))
        {
            // "default" explicitly requests auto-detection from the default file
            return settings.SourceLanguage.Equals("default", StringComparison.OrdinalIgnoreCase)
                ? null
                : settings.SourceLanguage;
        }

        if (!string.IsNullOrWhiteSpace(settings.LoadedConfiguration?.DefaultLanguageCode))
        {
            return settings.LoadedConfiguration.DefaultLanguageCode;
        }

        return null;
    }

    private static void ShowProviderNotConfiguredError(string provider)
    {
        AnsiConsole.MarkupLine($"[red]Error:[/] Provider '[cyan]{provider}[/]' is not configured.");
        AnsiConsole.WriteLine();
        AnsiConsole.MarkupLine("[yellow]To configure the provider:[/]");
        AnsiConsole.WriteLine();

        AnsiConsole.MarkupLine("[cyan]1. Secure credential store (recommended):[/]");
        AnsiConsole.MarkupLine($"   lrm config set-api-key --provider {provider} --key \"your-key\"");
        AnsiConsole.WriteLine();

        AnsiConsole.MarkupLine("[cyan]2. Environment variable:[/]");
        if (OperatingSystem.IsWindows())
        {
            AnsiConsole.MarkupLine($"   PowerShell: $env:LRM_{provider.ToUpperInvariant()}_API_KEY=\"your-key\"");
        }
        else
        {
            AnsiConsole.MarkupLine($"   export LRM_{provider.ToUpperInvariant()}_API_KEY=\"your-key\"");
        }
    }
}

/// <summary>
/// IProgress that invokes the handler synchronously under a lock (Progress&lt;T&gt; posts to the
/// thread pool in console apps, which reorders updates).
/// </summary>
internal sealed class SynchronousProgress<T> : IProgress<T>
{
    private readonly Action<T> _handler;
    private readonly object _lock = new();

    public SynchronousProgress(Action<T> handler) => _handler = handler;

    public void Report(T value)
    {
        lock (_lock)
        {
            _handler(value);
        }
    }
}
