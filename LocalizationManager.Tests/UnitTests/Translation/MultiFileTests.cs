// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class MultiFileTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public MultiFileTests()
    {
        _res.Write("values", "strings.xml", "<resources>\n    <string name=\"a\">Alpha text for the main screen</string>\n</resources>");
        _res.Write("values", "plurals.xml", "<resources>\n    <plurals name=\"p\"><item quantity=\"one\">%d day</item><item quantity=\"other\">%d days</item></plurals>\n</resources>");
        _res.Write("values", "onboarding.xml", "<resources>\n    <string name=\"o\">Welcome to the onboarding flow of the app</string>\n</resources>");
        _res.Write("values", "colors.xml", "<resources>\n    <color name=\"primary\">#FF0000</color>\n</resources>");
        _res.Write("values-de", "strings.xml", "<resources>\n</resources>");
    }

    public void Dispose() => _res.Dispose();

    [Theory]
    [InlineData("*.xml", new[] { "onboarding.xml", "plurals.xml", "strings.xml" })]
    [InlineData("all", new[] { "onboarding.xml", "plurals.xml", "strings.xml" })]
    [InlineData("strings.xml, plurals", new[] { "plurals.xml", "strings.xml" })]
    [InlineData("on*", new[] { "onboarding.xml" })]
    public void Discover_MatchesNamesAndGlobs_AndSkipsFilesWithoutStrings(string patterns, string[] expected)
    {
        var sets = ResourceSetDiscovery.Discover("android", _res.ResPath, patterns);
        Assert.Equal(expected, sets.Select(s => s.Name).ToArray());
    }

    [Fact]
    public void Discover_FromProjectRoot_FindsAppSrcMainRes()
    {
        var project = Path.Combine(Path.GetDirectoryName(_res.ResPath)!, "project");
        var res = Path.Combine(project, "app", "src", "main", "res");
        Directory.CreateDirectory(Path.GetDirectoryName(res)!);
        Directory.Move(_res.ResPath, res);
        try
        {
            Assert.Equal(3, ResourceSetDiscovery.Discover("android", project, "*").Count);
        }
        finally
        {
            Directory.Move(res, _res.ResPath);
        }
    }

    [Fact]
    public void Discover_UnsupportedBackend_Throws()
    {
        Assert.Throws<NotSupportedException>(() => ResourceSetDiscovery.Discover("resx", _res.ResPath, "*"));
    }

    [Fact]
    public async Task RunAsync_AllFiles_TranslatesEachAndCreatesMissingTargetFiles()
    {
        var sets = ResourceSetDiscovery.Discover("android", _res.ResPath, "*.xml");
        var reports = new System.Collections.Concurrent.ConcurrentBag<LanguageProgress>();

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(new FakeDeepLHandler())).RunAsync(
            sets,
            new TranslationJobOptions { SourceLanguage = "en", TargetLanguages = new[] { "de" }, CreateBackups = false },
            new TranslationJobRunnerTests.SyncProgress(reports.Add));

        Assert.Contains("[DE]Alpha text", _res.Read("values-de", "strings.xml"));
        Assert.Contains("[DE]Welcome", _res.Read("values-de", "onboarding.xml"));
        Assert.Contains("[DE]%d days", _res.Read("values-de", "plurals.xml"));
        Assert.False(_res.Exists("values-de", "colors.xml"));
        // One progress total per language across all files: 1 + 1 + 2 plural forms
        Assert.Equal(4, reports.Max(r => r.Total));
    }
}
