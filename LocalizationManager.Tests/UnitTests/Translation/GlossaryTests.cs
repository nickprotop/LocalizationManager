// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Commands;
using LocalizationManager.Core.Translation.Jobs;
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
}
