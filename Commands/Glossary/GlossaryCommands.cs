// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LocalizationManager.Core.Configuration;
using LocalizationManager.Core.Enums;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Core.Translation.Providers;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LocalizationManager.Commands.Glossary;

/// <summary>
/// Settings shared by the glossary commands: which glossary file and source language define the
/// glossaries the project uses.
/// </summary>
public class GlossarySettings : BaseFormattableCommandSettings
{
    [CommandOption("--glossary-file <PATH>")]
    [Description("Glossary file (default: lrm-glossary.json next to lrm.json or in the resource path)")]
    public string? GlossaryFile { get; set; }

    [CommandOption("--source-language <CODE>")]
    [Description("Source language of the glossaries (default: DefaultLanguageCode in lrm.json)")]
    public string? SourceLanguage { get; set; }
}

/// <summary>
/// Helpers for the glossary commands.
/// </summary>
internal static class GlossaryCommandSupport
{
    /// <summary>The DeepL provider, or null after printing why it is not available.</summary>
    public static DeepLProvider? GetDeepL(GlossarySettings settings)
    {
        var provider = TranslateCommand.ProviderFactoryOverride?.Invoke("deepl", settings.LoadedConfiguration)
            ?? TranslationProviderFactory.Create("deepl", settings.LoadedConfiguration);

        if (provider is DeepLProvider deepl && deepl.IsConfigured())
        {
            return deepl;
        }

        AnsiConsole.MarkupLine("[red]Error:[/] DeepL is not configured. Run: [cyan]lrm config set-api-key --provider deepl --key \"your-key\"[/]");
        return null;
    }

    public static GlossaryFile? LoadGlossaryFile(GlossarySettings settings)
    {
        var path = TranslateCommand.ResolveProjectFile(settings,
            settings.GlossaryFile ?? settings.LoadedConfiguration?.Translation?.GlossaryFile,
            Core.Translation.Jobs.GlossaryFile.DefaultFileName);
        return path == null ? null : Core.Translation.Jobs.GlossaryFile.Load(path);
    }

    public static string? GetSourceLanguage(GlossarySettings settings)
        => !string.IsNullOrWhiteSpace(settings.SourceLanguage)
            ? settings.SourceLanguage
            : settings.LoadedConfiguration?.DefaultLanguageCode is { Length: > 0 } code ? code : null;

    public static string Status(DeepLGlossary glossary, ISet<string> stale)
        => !glossary.Name.StartsWith(DeepLProvider.GlossaryFilePrefix, StringComparison.Ordinal)
            ? "not lrm"
            : stale.Contains(glossary.Id) ? "unused" : "in use";

    public static int Fail(Exception ex, string? apiKey)
    {
        AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(SecretRedactor.Redact(ex.Message, apiKey))}");
        return 1;
    }
}

/// <summary>
/// Lists the glossaries on the DeepL account and whether the project's glossary file uses them.
/// </summary>
public class GlossaryListCommand : AsyncCommand<GlossarySettings>
{
    public override async Task<int> ExecuteAsync(CommandContext context, GlossarySettings settings, CancellationToken cancellationToken = default)
    {
        string? apiKey = null;
        try
        {
            settings.LoadConfiguration();
            apiKey = ApiKeyResolver.GetApiKey("deepl", settings.LoadedConfiguration);
            var deepl = GlossaryCommandSupport.GetDeepL(settings);
            if (deepl == null)
            {
                return 1;
            }

            var glossaries = await deepl.ListGlossariesAsync(cancellationToken);
            var file = GlossaryCommandSupport.LoadGlossaryFile(settings);
            var source = GlossaryCommandSupport.GetSourceLanguage(settings);
            // Without a source language lrm cannot tell which of its glossaries are current
            var stale = source == null
                ? new HashSet<string>()
                : GlossaryFile.SelectStale(glossaries, file, source).Select(g => g.Id).ToHashSet();
            string Status(DeepLGlossary g) => source == null && g.Name.StartsWith(DeepLProvider.GlossaryFilePrefix, StringComparison.Ordinal)
                ? "lrm"
                : GlossaryCommandSupport.Status(g, stale);

            if (settings.GetOutputFormat() == OutputFormat.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    total = glossaries.Count,
                    glossaries = glossaries.Select(g => new
                    {
                        id = g.Id,
                        name = g.Name,
                        sourceLanguage = g.SourceLanguage,
                        targetLanguage = g.TargetLanguage,
                        entries = g.EntryCount,
                        created = g.CreatedAt,
                        status = Status(g)
                    })
                }, new JsonSerializerOptions { WriteIndented = true }));
                return 0;
            }

            var table = new Table().Border(TableBorder.Rounded)
                .AddColumn("Name").AddColumn("Languages").AddColumn(new TableColumn("Terms").RightAligned())
                .AddColumn("Created").AddColumn("Status");
            foreach (var g in glossaries)
            {
                table.AddRow(
                    Markup.Escape(g.Name),
                    $"{g.SourceLanguage} → {g.TargetLanguage}",
                    g.EntryCount.ToString(CultureInfo.InvariantCulture),
                    g.CreatedAt?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "-",
                    Status(g) switch
                    {
                        "unused" => "[yellow]unused[/]",
                        "in use" => "[green]in use[/]",
                        var other => other
                    });
            }
            AnsiConsole.Write(table);
            AnsiConsole.MarkupLine($"{glossaries.Count} glossar{(glossaries.Count == 1 ? "y" : "ies")} on the DeepL account.");
            if (source == null)
            {
                AnsiConsole.MarkupLine("[yellow]Set --source-language (or DefaultLanguageCode in lrm.json) to see which lrm glossaries are unused.[/]");
            }
            else if (stale.Count > 0)
            {
                AnsiConsole.MarkupLine($"{stale.Count} lrm glossar{(stale.Count == 1 ? "y is" : "ies are")} unused: [cyan]lrm glossary prune[/] deletes them.");
            }
            return 0;
        }
        catch (Exception ex)
        {
            return GlossaryCommandSupport.Fail(ex, apiKey);
        }
    }
}

/// <summary>
/// Deletes the DeepL glossaries lrm created that the project's glossary file no longer uses
/// (older term lists, removed languages). Glossaries lrm did not create are never deleted.
/// </summary>
public class GlossaryPruneCommand : AsyncCommand<GlossaryPruneCommand.Settings>
{
    public class Settings : GlossarySettings
    {
        [CommandOption("--all")]
        [Description("Delete every glossary lrm created, including the ones in use (they are recreated on the next translate)")]
        public bool All { get; set; }

        [CommandOption("--dry-run")]
        [Description("Show what would be deleted without deleting")]
        public bool DryRun { get; set; }

        [CommandOption("-y|--yes")]
        [Description("Skip the confirmation prompt")]
        public bool SkipConfirmation { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken = default)
    {
        string? apiKey = null;
        try
        {
            settings.LoadConfiguration();
            apiKey = ApiKeyResolver.GetApiKey("deepl", settings.LoadedConfiguration);

            var source = GlossaryCommandSupport.GetSourceLanguage(settings);
            if (source == null && !settings.All)
            {
                AnsiConsole.MarkupLine("[red]Error:[/] lrm needs the source language to tell which glossaries are still used: " +
                                       "set [cyan]--source-language[/] or DefaultLanguageCode in lrm.json (or use [cyan]--all[/]).");
                return 1;
            }

            var deepl = GlossaryCommandSupport.GetDeepL(settings);
            if (deepl == null)
            {
                return 1;
            }

            var glossaries = await deepl.ListGlossariesAsync(cancellationToken);
            var toDelete = settings.All
                ? GlossaryFile.SelectStale(glossaries, null, source ?? "")
                : GlossaryFile.SelectStale(glossaries, GlossaryCommandSupport.LoadGlossaryFile(settings), source!);

            if (toDelete.Count == 0)
            {
                AnsiConsole.MarkupLine("No unused lrm glossaries.");
                return 0;
            }

            foreach (var g in toDelete)
            {
                AnsiConsole.MarkupLine($"  {Markup.Escape(g.Name)} ({g.SourceLanguage} → {g.TargetLanguage}, {g.EntryCount} terms)");
            }

            if (settings.DryRun)
            {
                AnsiConsole.MarkupLine($"Dry run: would delete {toDelete.Count} glossar{(toDelete.Count == 1 ? "y" : "ies")}.");
                return 0;
            }

            if (!settings.SkipConfirmation &&
                !AnsiConsole.Confirm($"Delete {toDelete.Count} glossar{(toDelete.Count == 1 ? "y" : "ies")} from the DeepL account?", false))
            {
                return 0;
            }

            foreach (var g in toDelete)
            {
                await deepl.DeleteGlossaryAsync(g.Id, cancellationToken);
            }

            AnsiConsole.MarkupLine($"[green]Deleted {toDelete.Count} glossar{(toDelete.Count == 1 ? "y" : "ies")}.[/]");
            return 0;
        }
        catch (Exception ex)
        {
            return GlossaryCommandSupport.Fail(ex, apiKey);
        }
    }
}
