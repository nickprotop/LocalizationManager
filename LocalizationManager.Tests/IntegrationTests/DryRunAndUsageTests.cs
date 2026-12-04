// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Commands;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Tests.UnitTests.Translation;
using Spectre.Console.Cli;
using Xunit;

namespace LocalizationManager.Tests.IntegrationTests;

[Collection("TranslateCommand")]
public class DryRunAndUsageTests : IDisposable
{
    private readonly AndroidResFixture _res = new();
    private readonly FakeDeepLHandler _deepl = new() { CharacterCount = 120000, CharacterLimit = 500000 };

    public DryRunAndUsageTests()
    {
        TranslateCommand.ProviderFactoryOverride = (_, _) => FakeDeepLHandler.CreateProvider(_deepl);
    }

    public void Dispose()
    {
        TranslateCommand.ProviderFactoryOverride = null;
        _res.Dispose();
    }

    [Fact]
    public async Task DryRun_CountsCharactersAndRequestsPerLanguage_WithoutCallingTheApi()
    {
        _res.WriteStrings(120);
        _res.Write("values-de", "strings.xml", "<resources>\n    <string name=\"key_0\">Schon da</string>\n</resources>");

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(_deepl)).RunAsync(
            new[] { _res.Set() },
            new TranslationJobOptions { SourceLanguage = "en", TargetLanguages = new[] { "de", "el" }, DryRun = true });

        Assert.Empty(_deepl.Calls);
        Assert.False(_res.Exists("values-el", "strings.xml"));

        var de = result.Languages.Single(l => l.Language == "de");
        Assert.Equal(119, de.Total);
        Assert.Equal(1, de.Skipped);
        Assert.Equal(3, de.Requests); // 50 + 50 + 19
        Assert.Equal(Enumerable.Range(1, 119).Sum(i => $"Text number {i} for the sample".Length), de.Characters);

        var el = result.Languages.Single(l => l.Language == "el");
        Assert.Equal(120, el.Total);
        Assert.Equal(3, el.Requests);
    }

    [Fact]
    public void DryRunCommand_NeedsNoApiKey_AndWritesNothing()
    {
        _res.WriteStrings(5);
        TranslateCommand.ProviderFactoryOverride = (_, _) => new Core.Translation.Providers.DeepLProvider(apiKey: null);

        var exit = new CommandApp<TranslateCommand>().Run(new[]
        {
            "--path", _res.ResPath, "--provider", "deepl", "--target-languages", "fr", "--dry-run", "--format", "json"
        });

        Assert.Equal(0, exit);
        Assert.False(_res.Exists("values-fr", "strings.xml"));
    }

    [Fact]
    public void Usage_ShowsDeepLUsage()
    {
        Assert.Equal(0, new CommandApp<UsageCommand>().Run(new[] { "--format", "json" }));
    }

    [Fact]
    public void Usage_LimitReached_ReturnsOne()
    {
        _deepl.CharacterCount = 500000;
        Assert.Equal(1, new CommandApp<UsageCommand>().Run(Array.Empty<string>()));
    }

    [Fact]
    public async Task DeepLProvider_GetUsage_ReturnsCountAndLimit()
    {
        var usage = await FakeDeepLHandler.CreateProvider(_deepl).GetUsageAsync();
        Assert.Equal(120000, usage.CharacterCount);
        Assert.Equal(500000, usage.CharacterLimit);
    }

    [Fact]
    public void SecretRedactor_RemovesKeys()
    {
        var message = $"failed for key {FakeDeepLHandler.ApiKey} and abcdefab-1234-1234-1234-abcdefabcdef";
        var redacted = SecretRedactor.Redact(message, FakeDeepLHandler.ApiKey);
        Assert.DoesNotContain(FakeDeepLHandler.ApiKey, redacted);
        Assert.DoesNotContain("abcdefab-1234", redacted);
        Assert.Equal("failed for key *** and ***", redacted);
    }
}
