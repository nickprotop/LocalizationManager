// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LocalizationManager.Core.Configuration;
using LocalizationManager.Core.Enums;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Providers;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LocalizationManager.Commands;

/// <summary>
/// Shows the translation provider's account usage (DeepL: characters used / limit this period).
/// </summary>
public class UsageCommand : AsyncCommand<UsageCommand.Settings>
{
    public class Settings : BaseFormattableCommandSettings
    {
        [CommandOption("--provider <PROVIDER>")]
        [Description("Provider to query (only deepl reports usage). Default: deepl")]
        public string? Provider { get; set; }
    }

    public override async Task<int> ExecuteAsync(CommandContext context, Settings settings, CancellationToken cancellationToken = default)
    {
        string? apiKey = null;
        try
        {
            settings.LoadConfiguration();
            var providerName = settings.Provider ?? "deepl";
            if (!providerName.Equals("deepl", StringComparison.OrdinalIgnoreCase))
            {
                AnsiConsole.MarkupLine($"[red]Error:[/] Usage is only available for DeepL, not '{Markup.Escape(providerName)}'.");
                return 1;
            }

            apiKey = ApiKeyResolver.GetApiKey("deepl", settings.LoadedConfiguration);
            var provider = TranslateCommand.ProviderFactoryOverride?.Invoke("deepl", settings.LoadedConfiguration)
                ?? TranslationProviderFactory.Create("deepl", settings.LoadedConfiguration);

            if (provider is not DeepLProvider deepl || !deepl.IsConfigured())
            {
                AnsiConsole.MarkupLine("[red]Error:[/] DeepL is not configured. Run: [cyan]lrm config set-api-key --provider deepl --key \"your-key\"[/]");
                return 1;
            }

            var usage = await deepl.GetUsageAsync(cancellationToken);
            var remaining = usage.CharacterLimit.HasValue && usage.CharacterCount.HasValue
                ? Math.Max(0, usage.CharacterLimit.Value - usage.CharacterCount.Value)
                : (long?)null;
            var percent = usage.CharacterLimit is > 0 && usage.CharacterCount.HasValue
                ? Math.Round(100.0 * usage.CharacterCount.Value / usage.CharacterLimit.Value, 1)
                : (double?)null;

            if (settings.GetOutputFormat() == OutputFormat.Json)
            {
                Console.WriteLine(JsonSerializer.Serialize(new
                {
                    provider = "deepl",
                    characterCount = usage.CharacterCount,
                    characterLimit = usage.CharacterLimit,
                    remaining,
                    percentUsed = percent,
                    limitReached = usage.AnyLimitReached
                }, new JsonSerializerOptions { WriteIndented = true }));
            }
            else
            {
                var inv = CultureInfo.InvariantCulture;
                var table = new Table().Border(TableBorder.Rounded).AddColumn("DeepL").AddColumn(new TableColumn("Characters").RightAligned());
                table.AddRow("Used this period", usage.CharacterCount?.ToString("N0", inv) ?? "-");
                table.AddRow("Limit", usage.CharacterLimit?.ToString("N0", inv) ?? "unlimited");
                table.AddRow("Remaining", remaining?.ToString("N0", inv) ?? "-");
                table.AddRow("Used", percent.HasValue ? percent.Value.ToString("0.0", inv) + " %" : "-");
                AnsiConsole.Write(table);
                if (usage.AnyLimitReached)
                {
                    AnsiConsole.MarkupLine("[red]The DeepL limit has been reached.[/]");
                }
            }

            return usage.AnyLimitReached ? 1 : 0;
        }
        catch (Exception ex)
        {
            AnsiConsole.MarkupLine($"[red]Error:[/] {Markup.Escape(SecretRedactor.Redact(ex.Message, apiKey))}");
            return 1;
        }
    }
}
