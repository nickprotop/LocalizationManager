// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Commands;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Core.Translation.Providers;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class FormalityTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    [Fact]
    public async Task RunAsync_SendsPerLanguageFormality_AsPreferVariants()
    {
        _res.WriteStrings(2);
        var handler = new FakeDeepLHandler();

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(
            new[] { _res.Set() },
            new TranslationJobOptions
            {
                SourceLanguage = "en",
                TargetLanguages = new[] { "el", "de", "fr", "es" },
                CreateBackups = false,
                Formality = new Dictionary<string, string> { ["*"] = "less", ["fr"] = "more", ["es"] = "default" }
            });

        string? FormalityFor(string target) => handler.Calls.Single(c => c.Get("target_lang")!.Equals(target, StringComparison.OrdinalIgnoreCase)).Get("formality");
        Assert.Equal("prefer_less", FormalityFor("el"));
        Assert.Equal("prefer_less", FormalityFor("de"));
        Assert.Equal("prefer_more", FormalityFor("fr"));
        Assert.Null(FormalityFor("es")); // "default" is DeepL's default; the SDK omits it
    }

    [Fact]
    public void GetFormality_MatchesExactThenBaseThenWildcard()
    {
        var options = new TranslationJobOptions
        {
            TargetLanguages = Array.Empty<string>(),
            Formality = new Dictionary<string, string> { ["pt-BR"] = "less", ["pt"] = "more", ["*"] = "default" }
        };
        Assert.Equal("less", options.GetFormality("pt-BR"));
        Assert.Equal("more", options.GetFormality("pt-PT"));
        Assert.Equal("default", options.GetFormality("el"));
        Assert.Null(new TranslationJobOptions { TargetLanguages = Array.Empty<string>() }.GetFormality("el"));
    }

    [Fact]
    public void ResolveFormality_CliOverridesConfig_AndRejectsTypos()
    {
        var resolved = TranslateCommand.ResolveFormality("more", new Dictionary<string, string> { ["de"] = "less" });
        Assert.Equal("more", resolved!["*"]);
        Assert.Throws<ArgumentException>(() => TranslateCommand.ResolveFormality(null, new Dictionary<string, string> { ["de"] = "casual" }));
        Assert.Equal(DeepL.Formality.PreferLess, DeepLProvider.ParseFormality("less"));
    }
}
