// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LocalizationManager.Core.Backends.Resx;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Pre-filling missing texts from another resource set (an app's Android strings and its web
/// .resx share many texts): identical source texts take the other set's existing translation,
/// so only new texts are sent to the provider.
/// </summary>
public class ReuseFromTests : IDisposable
{
    private readonly AndroidResFixture _res = new();
    private readonly string _web = Path.Combine(Path.GetTempPath(), "lrm-reuse-" + Guid.NewGuid().ToString("N"));

    public ReuseFromTests() => Directory.CreateDirectory(_web);

    public void Dispose()
    {
        _res.Dispose();
        try { Directory.Delete(_web, recursive: true); } catch { }
    }

    private void WriteResx(string name, params (string Key, string Value)[] entries)
    {
        var sb = new StringBuilder(ResxTranslationTests.Header);
        foreach (var (key, value) in entries)
        {
            sb.Append(ResxTranslationTests.Data(key, value));
        }
        File.WriteAllText(Path.Combine(_web, name), sb.Append("</root>\n").ToString(), new UTF8Encoding(false));
    }

    private TranslationResourceSet WebSet()
    {
        var backend = new ResxResourceBackend();
        return TranslationResourceSet.Create(backend, backend.Discovery.DiscoverLanguages(_web));
    }

    private TranslationJobOptions Options(string language = "sv") => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { language },
        CreateBackups = false,
        ReuseSources = new[] { WebSet() }
    };

    [Fact]
    public async Task RunAsync_IdenticalSourceTextTranslatedInTheOtherSet_IsReusedWithoutARequest()
    {
        WriteResx("WebStrings.resx", ("Save", "Save"), ("Greeting", "Hello %1$s"), ("Delete", "Delete"));
        WriteResx("WebStrings.sv.resx", ("Save", "Spara"), ("Greeting", "Hej %1$s"));
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="save_button">Save</string>
                <string name="hello">Hello %1$s</string>
                <string name="delete">Delete</string>
                <string name="cancel">Cancel</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Equal(new[] { "Delete", "Cancel" }, handler.Calls.SelectMany(c => c.Texts));
        Assert.Equal(2, result.Languages[0].Reused);
        Assert.Equal(4, result.Languages[0].Translated);
        var sv = _res.Read("values-sv", "strings.xml");
        Assert.Contains("<string name=\"save_button\">Spara</string>", sv);
        Assert.Contains("<string name=\"hello\">Hej %1$s</string>", sv);
        Assert.Contains("[SV]Cancel", sv);
    }

    [Fact]
    public async Task RunAsync_OtherSetHasTheRegionalLanguage_IsReusedForTheBaseLanguage()
    {
        WriteResx("WebStrings.resx", ("Save", "Save"));
        WriteResx("WebStrings.sv-SE.resx", ("Save", "Spara"));
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="save_button">Save</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Empty(handler.Calls);
        Assert.Equal(1, result.Languages[0].Reused);
    }

    [Fact]
    public async Task RunAsync_SameSourceTranslatedDifferently_UsesTheMostCommonTranslation()
    {
        WriteResx("WebStrings.resx", ("A", "Open"), ("B", "Open"), ("C", "Open"));
        WriteResx("WebStrings.sv.resx", ("A", "Öppen"), ("B", "Öppna"), ("C", "Öppna"));
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="open">Open</string>
            </resources>
            """);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Contains("<string name=\"open\">Öppna</string>", _res.Read("values-sv", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_DryRun_CountsReusedTextsAsFree()
    {
        WriteResx("WebStrings.resx", ("Save", "Save"));
        WriteResx("WebStrings.sv.resx", ("Save", "Spara"));
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="save_button">Save</string>
                <string name="cancel">Cancel</string>
            </resources>
            """);

        var options = Options();
        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { _res.Set() }, new TranslationJobOptions
            {
                SourceLanguage = options.SourceLanguage,
                TargetLanguages = options.TargetLanguages,
                CreateBackups = false,
                ReuseSources = options.ReuseSources,
                DryRun = true
            });

        Assert.Equal("Cancel".Length, result.Languages[0].Characters);
        Assert.Equal(1, result.Languages[0].Reused);
        Assert.False(_res.Exists("values-sv", "strings.xml"));
    }
}
