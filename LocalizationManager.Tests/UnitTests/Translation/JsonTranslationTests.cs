// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LocalizationManager.Core.Backends.Json;
using LocalizationManager.Core.Configuration;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Translating JSON: a requested language without a file is created next to the source, in the
/// naming convention of the source (strings.it.json, or it.json for i18next).
/// </summary>
public class JsonTranslationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lrm-json-" + Guid.NewGuid().ToString("N"));

    public JsonTranslationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    private void Write(string name, string json)
        => File.WriteAllText(Path.Combine(_dir, name), json, new UTF8Encoding(false));

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "it" },
        CreateBackups = false
    };

    private static string Value(string path, params string[] keys)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var element = doc.RootElement;
        foreach (var key in keys)
        {
            element = element.GetProperty(key);
        }
        return element.GetString()!;
    }

    [Fact]
    public async Task RunAsync_StandardJson_CreatesBaseNameDotLanguageFile()
    {
        Write("strings.json", """{ "save": "Save", "dialog": { "title": "Hello {0}" } }""");
        var backend = new JsonResourceBackend();
        var set = TranslationResourceSet.Create(backend, backend.Discovery.DiscoverLanguages(_dir));

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { set }, Options());

        Assert.DoesNotContain(result.Warnings, w => w.Contains("skipped"));
        var target = Path.Combine(_dir, "strings.it.json");
        Assert.True(File.Exists(target));
        Assert.Equal("[IT]Save", Value(target, "save"));
        Assert.Equal("[IT]Hello {0}", Value(target, "dialog", "title"));
    }

    [Fact]
    public async Task RunAsync_I18next_CreatesLanguageCodeFile()
    {
        Write("en.json", """{ "save": "Save", "greeting": "Hello {{name}}" }""");
        var backend = new JsonResourceBackend(new JsonFormatConfiguration { I18nextCompatible = true });
        var set = TranslationResourceSet.Create(backend, backend.Discovery.DiscoverLanguages(_dir));

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { set }, Options());

        Assert.DoesNotContain(result.Warnings, w => w.Contains("skipped"));
        var target = Path.Combine(_dir, "it.json");
        Assert.True(File.Exists(target));
        Assert.Equal("[IT]Save", Value(target, "save"));
        Assert.Equal("[IT]Hello {{name}}", Value(target, "greeting"));
        Assert.False(File.Exists(Path.Combine(_dir, "strings.it.json")));
    }

    [Fact]
    public async Task RunAsync_I18next_NewFileIsDiscoveredAsTheLanguage()
    {
        Write("en.json", """{ "save": "Save" }""");
        var backend = new JsonResourceBackend(new JsonFormatConfiguration { I18nextCompatible = true });

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { TranslationResourceSet.Create(backend, backend.Discovery.DiscoverLanguages(_dir)) }, Options());

        var languages = backend.Discovery.DiscoverLanguages(_dir);
        Assert.Contains(languages, l => l.Code == "it" && !l.IsDefault);
        Assert.Contains(languages, l => l.IsDefault && l.FilePath.EndsWith("en.json"));
    }
}
