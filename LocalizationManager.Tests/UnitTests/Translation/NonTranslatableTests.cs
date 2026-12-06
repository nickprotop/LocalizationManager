// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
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

    private static TranslationJobOptions Options(string language = "de") => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { language },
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

    private const string DatePatterns = """
        <resources>
            <string name="card_due_date_pattern" translatable="false">MMM d</string>
            <string name="card_due_time_pattern" translatable="false">h:mm a</string>
            <string name="header_date_pattern" translatable="false">EEEE, MMMM d</string>
        </resources>
        """;

    private const string ItalianDatePatterns = """
        <resources xmlns:tools="http://schemas.android.com/tools">
            <!-- Italian order: day first -->
            <string name="card_due_date_pattern" tools:ignore="Untranslatable">d MMM</string>
            <string name="header_date_pattern" tools:ignore="Untranslatable">EEEE d MMMM</string>
        </resources>
        """;

    [Fact]
    public async Task RunAsync_LeavesPerLanguageOverridesOfNonTranslatableStringsUntouched()
    {
        _res.Write("values", "strings_date_patterns.xml", DatePatterns);
        var itPath = _res.Write("values-it", "strings_date_patterns.xml", ItalianDatePatterns);
        var before = File.ReadAllText(itPath);
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set("strings_date_patterns.xml") }, Options("it"));

        Assert.Empty(handler.Calls);
        Assert.Equal(before, File.ReadAllText(itPath));
        Assert.Empty(result.WrittenFiles);
        Assert.DoesNotContain(result.Warnings, w => w.Contains("removed"));
    }

    [Fact]
    public async Task RunAsync_KeepsOverridesWhenTranslatingOtherStringsOfTheSameFile()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="date_pattern" translatable="false">MMM d</string>
                <string name="hello">Hello</string>
                <string name="time_pattern" translatable="false">h:mm a</string>
            </resources>
            """);
        _res.Write("values-it", "strings.xml", """
            <resources xmlns:tools="http://schemas.android.com/tools">
                <string name="date_pattern" tools:ignore="Untranslatable">d MMM</string>
            </resources>
            """);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, Options("it"));

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains("<string name=\"date_pattern\" tools:ignore=\"Untranslatable\">d MMM</string>", it);
        Assert.Contains("[IT]Hello", it);
        Assert.DoesNotContain("time_pattern", it); // not created either
    }

    [Fact]
    public async Task RunAsync_OnlyNonTranslatableSource_DoesNotCreateTargetFile()
    {
        _res.Write("values", "strings_date_patterns.xml", DatePatterns);

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set("strings_date_patterns.xml") }, Options("it"));

        Assert.False(_res.Exists("values-it", "strings_date_patterns.xml"));
        Assert.Equal(3, result.Languages[0].NonTranslatable);
    }

    [Fact]
    public async Task RunAsync_TargetWithoutToolsAttributes_DoesNotDeclareToolsNamespace()
    {
        _res.Write("values", "strings.xml", Source);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, Options("it"));

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains("[IT]Hello", it);
        Assert.Contains("[IT]Translate me", it);
        Assert.DoesNotContain("tools:", it);
        Assert.DoesNotContain("xmlns:tools", it);
    }

    [Fact]
    public async Task RunAsync_ExistingTargetUsingTools_KeepsToolsNamespace()
    {
        _res.Write("values", "strings.xml", Source);
        _res.Write("values-it", "strings.xml", """
            <resources xmlns:tools="http://schemas.android.com/tools">
                <string name="hello" tools:ignore="Typos">Ciao</string>
            </resources>
            """);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, Options("it"));

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains("xmlns:tools=\"http://schemas.android.com/tools\"", it);
        Assert.Contains("<string name=\"hello\" tools:ignore=\"Typos\">Ciao</string>", it);
    }

    [Fact]
    public void Writer_FileWithoutToolsAttributes_DoesNotDeclareToolsNamespace()
    {
        var path = _res.Write("values-it", "strings.xml", """
            <resources xmlns:tools="http://schemas.android.com/tools">
                <string name="hello">Ciao</string>
            </resources>
            """);
        var language = new LanguageInfo { BaseName = "strings", Code = "it", Name = "Italian", IsDefault = false, FilePath = path };

        new AndroidResourceWriter().Write(new AndroidResourceReader().Read(language));

        Assert.DoesNotContain("xmlns:tools", _res.Read("values-it", "strings.xml"));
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
