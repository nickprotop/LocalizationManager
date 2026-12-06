// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using LocalizationManager.Core.Backends.Resx;
using LocalizationManager.Core.Models;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Translating a .resx set: missing target files are created, and files keep the layout of the
/// existing file (or, for a new file, of the source file) so diffs stay readable.
/// </summary>
public class ResxTranslationTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lrm-resx-" + Guid.NewGuid().ToString("N"));

    public ResxTranslationTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    // Header and one-line <data> entries as in the ASP.NET project (WebStrings.resx)
    internal const string Header =
        "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" +
        "<root>\n" +
        "  <!-- Web UI strings -->\n" +
        "  <resheader name=\"resmimetype\"><value>text/microsoft-resx</value></resheader>\n" +
        "  <resheader name=\"version\"><value>2.0</value></resheader>\n" +
        "  <resheader name=\"reader\"><value>System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>\n" +
        "  <resheader name=\"writer\"><value>System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089</value></resheader>\n";

    internal static string Data(string key, string value) =>
        $"  <data name=\"{key}\" xml:space=\"preserve\"><value>{value}</value></data>\n";

    private const string Footer = "</root>\n";

    private string WriteFile(string name, string content)
    {
        var path = Path.Combine(_dir, name);
        File.WriteAllText(path, content, new UTF8Encoding(false));
        return path;
    }

    private string Read(string name) => File.ReadAllText(Path.Combine(_dir, name));

    private TranslationResourceSet Set()
    {
        var backend = new ResxResourceBackend();
        return TranslationResourceSet.Create(backend, backend.Discovery.DiscoverLanguages(_dir));
    }

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "it" },
        CreateBackups = false
    };

    private void WriteSource()
        => WriteFile("WebStrings.resx", Header + Data("Save", "Save") + Data("Cancel", "Cancel") + Data("Hello", "Hello {0}") + Footer);

    [Fact]
    public async Task RunAsync_TargetLanguageWithoutFile_CreatesItWithTheSourceLayout()
    {
        WriteSource();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { Set() }, Options());

        Assert.DoesNotContain(result.Warnings, w => w.Contains("skipped"));
        Assert.Equal(3, result.Languages[0].Translated);
        Assert.Equal(
            Header + Data("Save", "[IT]Save") + Data("Cancel", "[IT]Cancel") + Data("Hello", "[IT]Hello {0}") + Footer,
            Read("WebStrings.it.resx"));
    }

    [Fact]
    public async Task RunAsync_HeaderOnlyTargetFile_GetsOneLineEntriesLikeTheSource()
    {
        WriteSource();
        WriteFile("WebStrings.it.resx", Header + Footer);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { Set() }, Options());

        Assert.Equal(
            Header + Data("Save", "[IT]Save") + Data("Cancel", "[IT]Cancel") + Data("Hello", "[IT]Hello {0}") + Footer,
            Read("WebStrings.it.resx"));
    }

    [Fact]
    public async Task RunAsync_ExistingTarget_KeepsItsLayoutAndOnlyAddsLines()
    {
        WriteSource();
        WriteFile("WebStrings.it.resx", Header + Data("Save", "Salva") + Footer);

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler()))
            .RunAsync(new[] { Set() }, Options());

        Assert.Equal(
            Header + Data("Save", "Salva") + Data("Cancel", "[IT]Cancel") + Data("Hello", "[IT]Hello {0}") + Footer,
            Read("WebStrings.it.resx"));
    }

    [Fact]
    public void Writer_UnchangedOneLineFile_IsWrittenByteForByte()
    {
        var content = Header + Data("Save", "Salva") + Data("Cancel", "Annulla") + Footer;
        var path = WriteFile("WebStrings.it.resx", content);
        var language = new LanguageInfo { BaseName = "WebStrings", Code = "it", Name = "Italian", FilePath = path };

        new ResxResourceWriter().Write(new ResxResourceReader().Read(language));

        Assert.Equal(content, Read("WebStrings.it.resx"));
    }

    public static TheoryData<string> TestDataResxFiles()
    {
        var data = new TheoryData<string>();
        var root = Path.Combine(AppContext.BaseDirectory, "TestData");
        foreach (var path in Directory.GetFiles(root, "*.resx", SearchOption.AllDirectories)
                     .Where(p => !p.Contains(".backups")))
        {
            data.Add(Path.GetRelativePath(root, path));
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(TestDataResxFiles))]
    public void Writer_UnchangedTestDataFile_IsWrittenByteForByte(string relativePath)
    {
        var original = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", relativePath));
        var path = Path.Combine(_dir, Path.GetFileName(relativePath));
        File.WriteAllBytes(path, original);
        var language = new LanguageInfo { BaseName = "x", Code = "", Name = "Default", IsDefault = true, FilePath = path };

        new ResxResourceWriter().Write(new ResxResourceReader().Read(language));

        Assert.Equal(Encoding.UTF8.GetString(original), Encoding.UTF8.GetString(File.ReadAllBytes(path)));
    }

    [Fact]
    public void Writer_CrLfFile_KeepsCrLfAndLayout()
    {
        var content = (Header + Data("Save", "Salva") + Footer).Replace("\n", "\r\n");
        var path = WriteFile("WebStrings.it.resx", content);
        var language = new LanguageInfo { BaseName = "WebStrings", Code = "it", Name = "Italian", FilePath = path };
        var file = new ResxResourceReader().Read(language);
        file.Entries.Add(new ResourceEntry { Key = "Cancel", Value = "Annulla" });

        new ResxResourceWriter().Write(file);

        Assert.Equal((Header + Data("Save", "Salva") + Data("Cancel", "Annulla") + Footer).Replace("\n", "\r\n"),
            Read("WebStrings.it.resx"));
    }

    [Fact]
    public void Writer_DeletedEntry_LeavesNoBlankLine()
    {
        var path = WriteFile("WebStrings.it.resx", Header + Data("Save", "Salva") + Data("Cancel", "Annulla") + Footer);
        var language = new LanguageInfo { BaseName = "WebStrings", Code = "it", Name = "Italian", FilePath = path };
        var file = new ResxResourceReader().Read(language);
        file.Entries.RemoveAll(e => e.Key == "Save");

        new ResxResourceWriter().Write(file);

        Assert.Equal(Header + Data("Cancel", "Annulla") + Footer, Read("WebStrings.it.resx"));
    }
}
