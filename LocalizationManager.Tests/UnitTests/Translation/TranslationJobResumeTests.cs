// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class TranslationJobResumeTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options(bool overwrite = false) => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "de" },
        CreateBackups = false,
        Overwrite = overwrite
    };

    [Fact]
    public async Task RunAsync_FailureOnThirdRequest_KeepsFirstTwoBatchesOnDisk()
    {
        _res.WriteStrings(120);
        var handler = new FakeDeepLHandler { FailOnCall = 3 };
        var runner = new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler));

        await Assert.ThrowsAsync<TranslationException>(() => runner.RunAsync(new[] { _res.Set() }, Options()));

        var saved = _res.Read("values-de", "strings.xml");
        Assert.Contains("[DE]Text number 99", saved);
        Assert.DoesNotContain("Text number 100", saved);
        Assert.Empty(Directory.GetFiles(Path.Combine(_res.ResPath, "values-de"), "*.tmp*"));
    }

    [Fact]
    public async Task RunAsync_Rerun_ResumesWithOnlyTheMissingTexts()
    {
        _res.WriteStrings(120);
        var failing = new FakeDeepLHandler { FailOnCall = 3 };
        await Assert.ThrowsAsync<TranslationException>(() =>
            new TranslationJobRunner(FakeDeepLHandler.CreateProvider(failing)).RunAsync(new[] { _res.Set() }, Options()));

        var handler = new FakeDeepLHandler();
        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        var call = Assert.Single(handler.Calls);
        Assert.Equal(20, call.Texts.Count);
        Assert.Equal("Text number 100 for the sample", call.Texts[0]);
        Assert.Equal(100, result.Languages[0].Skipped);
        Assert.Equal(20, result.Languages[0].Translated);

        var saved = _res.Read("values-de", "strings.xml");
        Assert.Contains("[DE]Text number 0", saved);
        Assert.Contains("[DE]Text number 119", saved);
    }

    [Fact]
    public async Task RunAsync_Overwrite_RetranslatesExistingTexts()
    {
        _res.WriteStrings(3);
        _res.Write("values-de", "strings.xml",
            "<resources>\n    <string name=\"key_0\">Alt</string>\n</resources>");
        var handler = new FakeDeepLHandler();

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options(overwrite: true));

        Assert.Equal(3, handler.Calls.Sum(c => c.Texts.Count));
        Assert.DoesNotContain(">Alt<", _res.Read("values-de", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_NewEntries_AreInsertedInSourceOrder()
    {
        _res.WriteStrings(3);
        _res.Write("values-de", "strings.xml",
            "<resources>\n    <string name=\"key_0\">Null</string>\n    <string name=\"key_2\">Zwei</string>\n</resources>");

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, Options());

        var saved = _res.Read("values-de", "strings.xml");
        Assert.True(saved.IndexOf("key_0") < saved.IndexOf("key_1"));
        Assert.True(saved.IndexOf("key_1") < saved.IndexOf("key_2"));
    }
}
