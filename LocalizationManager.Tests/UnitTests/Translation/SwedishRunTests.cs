// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Problems found translating an Android app and a .resx file into Swedish with DeepL:
/// text glued onto placeholders, changed whitespace and quoting, and date patterns translated.
/// </summary>
public class SwedishRunTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "sv" },
        CreateBackups = false,
        ContextMode = ContextMode.File
    };

    private Task<TranslationJobResult> Run(FakeDeepLHandler handler, TranslationJobOptions? options = null)
        => new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() }, options ?? Options());

    // --- 2. Text glued onto a placeholder ----------------------------------------------------

    /// <summary>
    /// Like DeepL: words are translated, and the space after a protected tag is lost
    /// ("&lt;x&gt;%1$d&lt;/x&gt; days" → "&lt;x&gt;%1$d&lt;/x&gt;dagar").
    /// </summary>
    private static string GlueAfterTags(string text) => Regex.Replace(
        text.Replace("days left", "dagar kvar").Replace("tasks", "uppgifter"), @"</x>\s+", "</x>");

    [Fact]
    public async Task RunAsync_TextGluedOntoPlaceholder_IsRetriedAloneWithTheSpaceInsideTheTag()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="left">%1$d days left</string>
                <string name="tasks">{0} tasks</string>
                <string name="hello">Hello</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler { Translate = (text, _, _) => GlueAfterTags(text) };

        var result = await Run(handler);

        Assert.Empty(result.Failures);
        var retries = handler.Calls.Skip(1).ToList();
        Assert.Equal(2, retries.Count);
        Assert.All(retries, c => Assert.Single(c.Texts));
        Assert.Contains(retries, c => c.Texts[0] == "<x>%1$d </x>days left");
        Assert.Contains(retries, c => c.Texts[0] == "<x>{0} </x>tasks");

        var sv = _res.Read("values-sv", "strings.xml");
        Assert.Contains(">%1$d dagar kvar<", sv);
        Assert.Contains(">{0} uppgifter<", sv);
    }

    [Fact]
    public async Task RunAsync_StrongerRetry_DropsTheSpaceInsideTheTagWhereTheTranslationHasOneOrEndsThere()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="left">Days left: %1$d of %2$d</string>
            </resources>
            """);
        // First answer glues a letter on; the retry moves the placeholders: one ends the text,
        // the other already has a space next to it
        var handler = new FakeDeepLHandler
        {
            Translate = (text, _, call) => text.Contains("<x> ")
                ? "Av <x> %2$d</x> återstår <x> %1$d</x>"
                : "Dagar kvar: <x>%1$d</x>av<x>%2$d</x>"
        };

        var result = await Run(handler);

        Assert.Empty(result.Failures);
        Assert.Contains(">Av %2$d återstår %1$d<", _res.Read("values-sv", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_StillGluedAfterTheStrongerRetry_IsReported()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="left">%1$d days left</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler { Translate = (_, _, _) => "<x>%1$d</x>a dagar kvar" };

        var result = await Run(handler);

        var failure = Assert.Single(result.Failures);
        Assert.Equal("left", failure.Key);
        Assert.Contains("'%1$d' became '%1$da'", failure.Reason);
        Assert.Equal(2, handler.Calls.Count);
    }

    // --- 3. Whitespace and Android quoting ---------------------------------------------------

    private void WriteSeparatorStrings() => _res.Write("values", "strings.xml", """
        <resources>
            <string name="today">"Today  ·  %1$s"</string>
            <string name="separator">", "</string>
            <string name="next">" Next "</string>
            <string name="plain">Plain text</string>
        </resources>
        """);

    /// <summary>Like DeepL: translates, and turns the spacing around "·" and at the ends into its own.</summary>
    private static string Respace(string text) => text
        .Replace("Today", "Idag").Replace("Next", "Nästa").Replace("Plain text", "Vanlig text")
        .Replace("  ·  ", "\u00A0·\u00A0").Trim();

    [Fact]
    public async Task RunAsync_WhitespaceAroundSeparatorsAndAtTheEnds_IsWrittenAsInTheSource()
    {
        WriteSeparatorStrings();
        var handler = new FakeDeepLHandler { Translate = (text, _, _) => Respace(text) };

        var result = await Run(handler);

        Assert.Empty(result.Failures);
        var sv = _res.Read("values-sv", "strings.xml");
        Assert.Contains("<string name=\"today\">\"Idag  ·  %1$s\"</string>", sv);
        Assert.Contains("<string name=\"next\">\" Nästa \"</string>", sv);
    }

    [Fact]
    public async Task RunAsync_QuotedSourceStrings_StayQuotedInTheTranslation()
    {
        WriteSeparatorStrings();

        await Run(new FakeDeepLHandler { Translate = (text, _, _) => Respace(text) });

        var sv = _res.Read("values-sv", "strings.xml");
        Assert.Contains("<string name=\"separator\">\", \"</string>", sv);
        Assert.Contains("<string name=\"plain\">Vanlig text</string>", sv);
        Assert.DoesNotContain("\\u0020", sv);
    }

    [Fact]
    public async Task RunAsync_QuotedStringsAlreadyInTheTarget_KeepTheirForm()
    {
        WriteSeparatorStrings();
        _res.Write("values-sv", "strings.xml", """
            <resources>
                <string name="separator">", "</string>
                <string name="quote">"It's  here"</string>
            </resources>
            """);

        await Run(new FakeDeepLHandler { Translate = (text, _, _) => Respace(text) });

        var sv = _res.Read("values-sv", "strings.xml");
        Assert.Contains("<string name=\"separator\">\", \"</string>", sv);
        Assert.Contains("<string name=\"quote\">\"It's  here\"</string>", sv);
    }

    [Fact]
    public async Task RunAsync_TranslationChangedTheSeparator_KeepsItsOwnWhitespace()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="today">"Today  ·  %1$s"</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler { Translate = (text, _, _) => text.Replace("Today  ·  ", "Idag - ") };

        await Run(handler);

        Assert.Contains("\"Idag - %1$s\"", _res.Read("values-sv", "strings.xml"));
    }

    [Theory]
    [InlineData("Today  ·  {0}", "Idag\u00A0·\u00A0{0}", "Idag  ·  {0}")]
    [InlineData("{0}  |  {1}", "{0} | {1}", "{0}  |  {1}")]
    [InlineData("Hello {0}, welcome", "Hej {0}, välkommen", "Hej {0}, välkommen")]
    [InlineData("Name: {0}", "Nom\u202F: {0}", "Nom\u202F: {0}")]          // the translation's own typography
    [InlineData("Saved  ·  {0}", "Sparat • {0}", "Sparat • {0}")]           // the separator itself changed
    [InlineData("  Indented", "Indraget", "  Indraget")]
    [InlineData("Ends with space ", "Slutar med mellanslag", "Slutar med mellanslag ")]
    public void WhitespaceRestorer_RestoresTheSourcesWhitespaceAroundUnchangedSeparators(string source, string translation, string expected)
    {
        Assert.Equal(expected, WhitespaceRestorer.Restore(source, translation, new PlaceholderProtector()));
    }
}
