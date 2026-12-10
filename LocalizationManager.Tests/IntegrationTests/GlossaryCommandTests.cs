// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LocalizationManager.Commands;
using LocalizationManager.Commands.Glossary;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Tests.UnitTests.Translation;
using Spectre.Console.Cli;
using Xunit;

namespace LocalizationManager.Tests.IntegrationTests;

/// <summary>
/// `lrm glossary list` and `lrm glossary prune`: see and delete the DeepL glossaries lrm created.
/// </summary>
[Collection("TranslateCommand")]
public class GlossaryCommandTests : IDisposable
{
    private readonly AndroidResFixture _res = new();
    private readonly FakeDeepLHandler _deepl = new();
    private readonly string _current;

    public GlossaryCommandTests()
    {
        TranslateCommand.ProviderFactoryOverride = (_, _) => FakeDeepLHandler.CreateProvider(_deepl);
        _res.WriteStrings(1);
        var glossaryPath = Path.Combine(_res.ResPath, GlossaryFile.DefaultFileName);
        File.WriteAllText(glossaryPath, """{ "terms": { "sv": { "habit": "vana" } } }""");
        _current = GlossaryFile.GlossaryName("en", "sv", GlossaryFile.Load(glossaryPath).GetTerms("sv")!);

        _deepl.AddGlossary(_current, "en", "sv", id: "current");
        _deepl.AddGlossary("lrm-en-sv-0123456789ab", "en", "sv", id: "old-terms");
        _deepl.AddGlossary("lrm-en-de-0123456789ab", "en", "de", id: "removed-language");
        _deepl.AddGlossary("Marketing", "en", "fr", id: "not-ours");
    }

    public void Dispose()
    {
        TranslateCommand.ProviderFactoryOverride = null;
        _res.Dispose();
    }

    private string[] Args(params string[] extra)
        => new[] { "--path", _res.ResPath, "--source-language", "en" }.Concat(extra).ToArray();

    private static (int Exit, string Output) Run<TCommand>(string[] args) where TCommand : class, ICommand
    {
        var output = new StringWriter();
        var original = Console.Out;
        Console.SetOut(output);
        try
        {
            return (new CommandApp<TCommand>().Run(args), output.ToString());
        }
        finally
        {
            Console.SetOut(original);
        }
    }

    [Fact]
    public void Prune_DeletesOnlyLrmGlossariesTheGlossaryFileNoLongerUses()
    {
        var (exit, _) = Run<GlossaryPruneCommand>(Args("--yes"));

        Assert.Equal(0, exit);
        Assert.Equal(new[] { "old-terms", "removed-language" }, _deepl.GlossariesDeleted.OrderBy(id => id));
        Assert.Equal(new[] { "current", "not-ours" }, _deepl.Glossaries.Select(g => (string)g["glossary_id"]!).OrderBy(id => id));
    }

    [Fact]
    public void Prune_DryRun_DeletesNothing()
    {
        var (exit, _) = Run<GlossaryPruneCommand>(Args("--dry-run"));

        Assert.Equal(0, exit);
        Assert.Empty(_deepl.GlossariesDeleted);
    }

    [Fact]
    public void Prune_All_DeletesEveryLrmGlossaryButNoOthers()
    {
        var (exit, _) = Run<GlossaryPruneCommand>(Args("--all", "--yes"));

        Assert.Equal(0, exit);
        Assert.Equal(new[] { "not-ours" }, _deepl.Glossaries.Select(g => (string)g["glossary_id"]!));
    }

    [Fact]
    public void List_Json_MarksWhichGlossariesTheProjectUses()
    {
        var (exit, output) = Run<GlossaryListCommand>(Args("--format", "json"));

        Assert.Equal(0, exit);
        using var json = JsonDocument.Parse(output);
        var items = json.RootElement.GetProperty("glossaries").EnumerateArray()
            .ToDictionary(g => g.GetProperty("id").GetString()!, g => g.GetProperty("status").GetString());
        Assert.Equal("in use", items["current"]);
        Assert.Equal("unused", items["old-terms"]);
        Assert.Equal("unused", items["removed-language"]);
        Assert.Equal("not lrm", items["not-ours"]);
        Assert.Equal(4, json.RootElement.GetProperty("total").GetInt32());
    }
}
