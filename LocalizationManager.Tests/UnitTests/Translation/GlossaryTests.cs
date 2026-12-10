// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Commands;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Core.Translation.Providers;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class GlossaryTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private string WriteGlossary(string json)
    {
        var path = Path.Combine(Path.GetDirectoryName(_res.ResPath)!, "lrm-glossary.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Load_ReadsDoNotTranslateAndTerms()
    {
        var glossary = GlossaryFile.Load(WriteGlossary("""
            {
              "doNotTranslate": ["TaskRhythm", "Focus Mode"],
              "terms": { "de": { "habit": "Gewohnheit" }, "el": { "habit": "συνήθεια" } }
            }
            """));

        Assert.Equal(new[] { "TaskRhythm", "Focus Mode" }, glossary.DoNotTranslate);
        Assert.Equal("Gewohnheit", glossary.GetTerms("de")!["habit"]);
        Assert.Equal("συνήθεια", glossary.GetTerms("el-GR")!["habit"]);
        Assert.Null(glossary.GetTerms("fr"));
    }

    [Fact]
    public void Load_TermWithTab_IsRejected()
    {
        Assert.Throws<InvalidDataException>(() => GlossaryFile.Load(WriteGlossary("""{ "terms": { "de": { "a\tb": "c" } } }""")));
    }

    [Fact]
    public void GlossaryName_DependsOnContentNotOrder()
    {
        var a = GlossaryFile.GlossaryName("en", "de", new Dictionary<string, string> { ["x"] = "1", ["y"] = "2" });
        var b = GlossaryFile.GlossaryName("en", "de", new Dictionary<string, string> { ["y"] = "2", ["x"] = "1" });
        var c = GlossaryFile.GlossaryName("en", "de", new Dictionary<string, string> { ["x"] = "1", ["y"] = "3" });
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.StartsWith("lrm-en-de-", a);
    }

    [Fact]
    public async Task DoNotTranslateTerms_AreProtectedForEveryLanguage()
    {
        _res.Write("values", "strings.xml",
            "<resources>\n    <string name=\"a\">Start Focus Mode in TaskRhythm whenever you need to concentrate</string>\n</resources>");
        var handler = new FakeDeepLHandler();

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() },
            new TranslationJobOptions
            {
                SourceLanguage = "en",
                TargetLanguages = new[] { "el" },
                CreateBackups = false,
                DoNotTranslateTerms = new[] { "TaskRhythm", "Focus Mode" }
            });

        Assert.Equal("Start <x>Focus Mode</x> in <x>TaskRhythm</x> whenever you need to concentrate",
            handler.Calls.Single().Texts.Single());
    }

    [Fact]
    public async Task PrepareGlossaries_CreatesDeepLGlossaryPerPair_AndRequestsUseIt()
    {
        var glossary = GlossaryFile.Load(WriteGlossary("""{ "terms": { "de": { "habit": "Gewohnheit" } } }"""));
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler);
        var warnings = new List<string>();

        var ids = await TranslateCommand.PrepareGlossariesAsync(glossary, provider, "en", new[] { "de", "fr" }, false, warnings, default);

        Assert.Empty(warnings);
        var created = Assert.Single(handler.GlossariesCreated);
        Assert.Contains("|en|de|", created);
        Assert.Contains("habit\tGewohnheit", created);
        Assert.False(ids!.ContainsKey("fr"));

        _res.WriteStrings(1);
        await new TranslationJobRunner(provider).RunAsync(new[] { _res.Set() },
            new TranslationJobOptions { SourceLanguage = "en", TargetLanguages = new[] { "de" }, CreateBackups = false, GlossaryIds = ids });
        Assert.Equal(ids["de"], handler.Calls.Single().Get("glossary_id"));
    }

    [Fact]
    public async Task PrepareGlossaries_WithoutSourceLanguage_Warns()
    {
        var glossary = GlossaryFile.Load(WriteGlossary("""{ "terms": { "de": { "habit": "Gewohnheit" } } }"""));
        var warnings = new List<string>();

        var ids = await TranslateCommand.PrepareGlossariesAsync(glossary,
            FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()), null, new[] { "de" }, false, warnings, default);

        Assert.Null(ids);
        Assert.Contains("source language", Assert.Single(warnings));
    }

    // ---- Reuse, limits, list and prune ----

    private GlossaryFile GermanGlossary()
        => GlossaryFile.Load(WriteGlossary("""{ "terms": { "de": { "habit": "Gewohnheit" } } }"""));

    [Fact]
    public async Task PrepareGlossaries_SecondRun_ReusesTheGlossaryInsteadOfCreatingAnother()
    {
        var glossary = GermanGlossary();
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler);

        var first = await TranslateCommand.PrepareGlossariesAsync(glossary, provider, "en", new[] { "de" }, false, new List<string>(), default);
        var warnings = new List<string>();
        var second = await TranslateCommand.PrepareGlossariesAsync(glossary, provider, "en", new[] { "de" }, false, warnings, default);

        Assert.Empty(warnings);
        Assert.Single(handler.GlossariesCreated);
        Assert.Equal(first!["de"], second!["de"]);
    }

    [Fact]
    public void GlossaryName_UsesDeepLGlossaryLanguages_SoRegionalCodesShareTheName()
    {
        var terms = new Dictionary<string, string> { ["habit"] = "vana" };
        Assert.Equal(GlossaryFile.GlossaryName("en", "sv", terms), GlossaryFile.GlossaryName("en-US", "sv-SE", terms));
        Assert.StartsWith("lrm-en-sv-", GlossaryFile.GlossaryName("en_US", "sv_SE", terms));
    }

    [Fact]
    public async Task PrepareGlossaries_GlossaryCountLimitReached_SaysSoAndHowToFixIt()
    {
        var handler = new FakeDeepLHandler { GlossaryLimit = 2 };
        handler.AddGlossary("lrm-en-de-000000000000", "en", "de");
        handler.AddGlossary("Marketing", "en", "fr");
        var warnings = new List<string>();

        var ids = await TranslateCommand.PrepareGlossariesAsync(GermanGlossary(), FakeDeepLHandler.CreateProvider(handler),
            "en", new[] { "de" }, false, warnings, default);

        Assert.False(ids!.ContainsKey("de"));
        var warning = Assert.Single(warnings);
        Assert.Contains("number of glossaries", warning);
        Assert.Contains("2 glossaries", warning);
        Assert.Contains("1 created by lrm", warning);
        Assert.Contains("lrm glossary prune", warning);
        Assert.DoesNotContain(FakeDeepLHandler.ApiKey, warning);
    }

    [Fact]
    public async Task PrepareGlossaries_CharacterLimitReached_SaysItIsTheCharacterLimit()
    {
        var handler = new FakeDeepLHandler { GlossaryLimit = 1, CharacterCount = 500000, CharacterLimit = 500000 };
        handler.AddGlossary("Marketing", "en", "fr");
        var warnings = new List<string>();

        await TranslateCommand.PrepareGlossariesAsync(GermanGlossary(), FakeDeepLHandler.CreateProvider(handler),
            "en", new[] { "de" }, false, warnings, default);

        var warning = Assert.Single(warnings);
        Assert.Contains("character limit", warning);
        Assert.Contains("500,000 of 500,000", warning);
        Assert.DoesNotContain("lrm glossary prune", warning);
    }

    [Fact]
    public async Task ListAndDeleteGlossaries_UseTheAccountsGlossaries()
    {
        var handler = new FakeDeepLHandler();
        handler.AddGlossary("lrm-en-de-aaaaaaaaaaaa", "en", "de", id: "id-1");
        handler.AddGlossary("Marketing", "en", "fr", id: "id-2");
        var provider = FakeDeepLHandler.CreateProvider(handler);

        var list = await provider.ListGlossariesAsync();
        Assert.Equal(new[] { "lrm-en-de-aaaaaaaaaaaa", "Marketing" }, list.Select(g => g.Name));
        Assert.Equal("id-1", list[0].Id);
        Assert.Equal("en", list[0].SourceLanguage);
        Assert.Equal("de", list[0].TargetLanguage);

        await provider.DeleteGlossaryAsync("id-1");
        Assert.Equal(new[] { "id-1" }, handler.GlossariesDeleted);
        Assert.Single(await provider.ListGlossariesAsync());
    }

    [Fact]
    public void SelectStale_KeepsTheProjectsCurrentGlossariesAndOthersOwnGlossaries()
    {
        var glossary = GermanGlossary();
        var current = GlossaryFile.GlossaryName("en", "de", glossary.GetTerms("de")!);
        var all = new[]
        {
            new DeepLGlossary("1", current, "en", "de", 1, null),
            new DeepLGlossary("2", "lrm-en-de-0123456789ab", "en", "de", 1, null),   // older terms
            new DeepLGlossary("3", "lrm-en-sv-0123456789ab", "en", "sv", 1, null),   // language no longer in the file
            new DeepLGlossary("4", "Marketing", "en", "fr", 1, null)                  // not made by lrm
        };

        var stale = GlossaryFile.SelectStale(all, glossary, "en");

        Assert.Equal(new[] { "2", "3" }, stale.Select(g => g.Id));
        // Without a glossary file every lrm glossary is unused; others are never touched
        Assert.Equal(new[] { "1", "2", "3" }, GlossaryFile.SelectStale(all, null, "en").Select(g => g.Id));
    }
}
