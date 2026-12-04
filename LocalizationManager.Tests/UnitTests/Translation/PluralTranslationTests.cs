// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Backends.Android;
using LocalizationManager.Core.Models;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class PluralTranslationTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private const string Source = """
        <resources>
            <plurals name="tasks_left">
                <item quantity="one">%d task left</item>
                <item quantity="other">%d tasks left</item>
            </plurals>
        </resources>
        """;

    private ResourceEntry ReadPlural(string folder)
    {
        var set = _res.Set();
        var lang = set.Languages.Single(l => l.FilePath.Contains($"{folder}{System.IO.Path.DirectorySeparatorChar}"));
        return new AndroidResourceReader().Read(lang).Entries.Single(e => e.Key == "tasks_left");
    }

    private async Task<Core.Translation.Jobs.TranslationJobResult> Run(FakeDeepLHandler handler, params string[] languages)
        => await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() },
            new TranslationJobOptions { SourceLanguage = "en", TargetLanguages = languages, CreateBackups = false });

    [Theory]
    [InlineData("el", new[] { "one", "other" })]
    [InlineData("de", new[] { "one", "other" })]
    [InlineData("es", new[] { "one", "many", "other" })]
    [InlineData("fr", new[] { "one", "many", "other" })]
    [InlineData("ru", new[] { "one", "few", "many", "other" })]
    [InlineData("ar", new[] { "zero", "one", "two", "few", "many", "other" })]
    [InlineData("ja", new[] { "other" })]
    [InlineData("pt-rBR", new[] { "one", "many", "other" })]
    public void PluralRules_KnowsCldrCategories(string language, string[] expected)
    {
        Assert.Equal(expected, PluralRules.GetCategories(language));
    }

    [Fact]
    public void PluralRules_OneCoversZero_FrenchYesGermanNoPortugalNo()
    {
        Assert.True(PluralRules.OneCoversZero("fr"));
        Assert.True(PluralRules.OneCoversZero("pt-BR"));
        Assert.False(PluralRules.OneCoversZero("pt-PT"));
        Assert.False(PluralRules.OneCoversZero("de"));
        Assert.Null(PluralRules.GetCategories("xx"));
    }

    [Fact]
    public async Task RunAsync_AddsManyForSpanishAndFrench_FromOtherText()
    {
        _res.Write("values", "strings.xml", Source);
        var handler = new FakeDeepLHandler();

        await Run(handler, "es", "fr", "el");

        foreach (var (folder, tag) in new[] { ("values-es", "ES"), ("values-fr", "FR") })
        {
            var plural = ReadPlural(folder);
            Assert.Equal(new[] { "many", "one", "other" }, plural.PluralForms!.Keys.OrderBy(k => k));
            Assert.Equal($"[{tag}]%d tasks left", plural.PluralForms["many"]);
            Assert.Equal($"[{tag}]%d task left", plural.PluralForms["one"]);
        }

        var el = ReadPlural("values-el");
        Assert.Equal(new[] { "one", "other" }, el.PluralForms!.Keys.OrderBy(k => k));

        // All forms of one key travel in one request
        Assert.All(handler.Calls, c => Assert.True(c.Texts.Count is 2 or 3));
    }

    [Fact]
    public async Task RunAsync_DropsQuantitiesTheLanguageDoesNotUse()
    {
        _res.Write("values", "strings.xml", Source);
        _res.Write("values-de", "strings.xml", """
            <resources>
                <plurals name="tasks_left">
                    <item quantity="one">%d Aufgabe übrig</item>
                    <item quantity="few">%d Aufgaben (few)</item>
                    <item quantity="other">%d Aufgaben übrig</item>
                </plurals>
            </resources>
            """);
        var handler = new FakeDeepLHandler();

        await Run(handler, "de");

        Assert.Empty(handler.Calls);
        var de = _res.Read("values-de", "strings.xml");
        Assert.DoesNotContain("quantity=\"few\"", de);
        Assert.Contains("%d Aufgabe übrig", de);
    }

    [Fact]
    public async Task RunAsync_FillsOnlyMissingQuantities()
    {
        _res.Write("values", "strings.xml", Source);
        _res.Write("values-fr", "strings.xml", """
            <resources>
                <plurals name="tasks_left">
                    <item quantity="one">%d tâche restante</item>
                    <item quantity="other">%d tâches restantes</item>
                </plurals>
            </resources>
            """);
        var handler = new FakeDeepLHandler();

        await Run(handler, "fr");

        var call = Assert.Single(handler.Calls);
        Assert.Equal(new[] { "<x>%d</x> tasks left" }, call.Texts);
        var fr = ReadPlural("values-fr");
        Assert.Equal("%d tâche restante", fr.PluralForms!["one"]);
        Assert.Equal("[FR]%d tasks left", fr.PluralForms["many"]);
    }

    [Fact]
    public async Task RunAsync_OneWithoutNumber_WarnsForLanguagesWhereOneCoversZero()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <plurals name="tasks_left">
                    <item quantity="one">One task left</item>
                    <item quantity="other">%d tasks left</item>
                </plurals>
            </resources>
            """);

        var result = await Run(new FakeDeepLHandler(), "fr", "de");

        var warning = Assert.Single(result.Warnings);
        Assert.Contains("[fr] tasks_left", warning);
        Assert.Contains("also used for 0", warning);
    }
}
