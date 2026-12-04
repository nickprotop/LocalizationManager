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

public class NonTranslatableTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private const string Source = """
        <resources xmlns:tools="http://schemas.android.com/tools">
            <string name="app_name" translatable="false">TaskRhythm</string>
            <string name="api_url" tools:ignore="MissingTranslation">https://api.example.com</string>
            <string name="lint_only" tools:ignore="UnusedResources">Translate me</string>
            <string name="hello">Hello</string>
            <plurals name="fixed_count" translatable="false">
                <item quantity="one">1</item>
                <item quantity="other">n</item>
            </plurals>
            <string-array name="units" translatable="false">
                <item>km</item>
                <item>mi</item>
            </string-array>
        </resources>
        """;

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "de" },
        CreateBackups = false
    };

    [Fact]
    public async Task RunAsync_SkipsNonTranslatableStrings_AndDoesNotWriteThem()
    {
        _res.Write("values", "strings.xml", Source);
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        var sent = handler.Calls.SelectMany(c => c.Texts).ToList();
        Assert.Equal(new[] { "Translate me", "Hello" }, sent);
        Assert.Equal(5, result.Languages[0].NonTranslatable);

        var de = _res.Read("values-de", "strings.xml");
        Assert.DoesNotContain("app_name", de);
        Assert.DoesNotContain("api_url", de);
        Assert.DoesNotContain("fixed_count", de);
        Assert.DoesNotContain("units", de);
        Assert.Contains("[DE]Hello", de);
    }

    [Fact]
    public async Task RunAsync_RemovesNonTranslatableCopiesFromEarlierRuns()
    {
        _res.Write("values", "strings.xml", Source);
        _res.Write("values-de", "strings.xml", """
            <resources>
                <string name="app_name">TaskRhythm</string>
                <string name="hello">Hallo</string>
                <string name="lint_only">Übersetz mich</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Empty(handler.Calls);
        Assert.Equal(1, result.Languages[0].RemovedNonTranslatable);
        var de = _res.Read("values-de", "strings.xml");
        Assert.DoesNotContain("app_name", de);
        Assert.Contains("Hallo", de);
    }

    [Fact]
    public async Task RunAsync_DoNotTranslateXml_IsSkippedEntirely()
    {
        _res.Write("values", "donottranslate.xml", "<resources>\n    <string name=\"brand\">TaskRhythm</string>\n</resources>");
        var handler = new FakeDeepLHandler();

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set("donottranslate.xml") }, Options());

        Assert.Empty(handler.Calls);
        Assert.False(_res.Exists("values-de", "donottranslate.xml"));
    }

    [Fact]
    public void ReaderWriter_RoundTripsTranslatableAndToolsIgnore()
    {
        var path = _res.Write("values", "strings.xml", Source);
        var language = new LanguageInfo { BaseName = "strings", Code = "", Name = "Default", IsDefault = true, FilePath = path };

        var file = new AndroidResourceReader().Read(language);
        new AndroidResourceWriter().Write(file);
        var written = _res.Read("values", "strings.xml");

        Assert.Contains("xmlns:tools=\"http://schemas.android.com/tools\"", written);
        Assert.Contains("<string name=\"api_url\" tools:ignore=\"MissingTranslation\">", written);
        Assert.Contains("<string name=\"lint_only\" tools:ignore=\"UnusedResources\">", written);
        Assert.Contains("<plurals name=\"fixed_count\" translatable=\"false\">", written);
        Assert.Contains("<string-array name=\"units\" translatable=\"false\">", written);
        Assert.DoesNotContain("<!--", written); // markers never leak into comments

        var reread = new AndroidResourceReader().Read(language);
        Assert.True(AndroidMarkers.IsNonTranslatable(reread.Entries.Single(e => e.Key == "api_url")));
        Assert.False(AndroidMarkers.IsNonTranslatable(reread.Entries.Single(e => e.Key == "lint_only")));
    }
}
