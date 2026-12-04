// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using LocalizationManager.Commands;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Tests.UnitTests.Translation;
using Spectre.Console.Cli;
using Xunit;

namespace LocalizationManager.Tests.IntegrationTests;

/// <summary>
/// Runs `lrm translate` end to end against the in-process fake DeepL API.
/// </summary>
[Collection("TranslateCommand")]
public class TranslateCommandIntegrationTests : IDisposable
{
    private readonly AndroidResFixture _res = new();
    private readonly FakeDeepLHandler _deepl = new();

    public TranslateCommandIntegrationTests()
    {
        TranslateCommand.ProviderFactoryOverride = (_, _) => FakeDeepLHandler.CreateProvider(_deepl);
    }

    public void Dispose()
    {
        TranslateCommand.ProviderFactoryOverride = null;
        _res.Dispose();
    }

    private int Run(params string[] args)
    {
        var app = new CommandApp<TranslateCommand>();
        var all = new List<string>(args) { "--path", _res.ResPath, "--provider", "deepl", "--no-cache", "--no-backup", "--format", "json" };
        return app.Run(all.ToArray());
    }

    [Fact]
    public void Translate_WithoutFlags_TranslatesMissingTextsInBatches()
    {
        _res.WriteStrings(60);
        _res.Write("values-de", "strings.xml", "<resources>\n</resources>");
        _res.Write("values-fr", "strings.xml", "<resources>\n</resources>");

        var exit = Run("--source-language", "en");

        Assert.Equal(0, exit);
        Assert.Equal(4, _deepl.Calls.Count); // 50 + 10 per language
        Assert.Contains("[DE]Text number 59", _res.Read("values-de", "strings.xml"));
        Assert.Contains("[FR]Text number 59", _res.Read("values-fr", "strings.xml"));
    }

    [Fact]
    public void Translate_OnlyMissingWithOverwrite_IsRejected()
    {
        _res.WriteStrings(1);
        Assert.Equal(1, Run("--only-missing", "--overwrite", "--target-languages", "de"));
        Assert.Empty(_deepl.Calls);
    }

    [Fact]
    public void Translate_PicksUpContextFileFromResourcePath()
    {
        _res.Write("values", "strings.xml", "<resources>\n    <string name=\"skip\">Skip</string>\n</resources>");
        System.IO.File.WriteAllText(System.IO.Path.Combine(_res.ResPath, "lrm-context.json"),
            "{ \"project\": \"TaskRhythm planner\", \"keys\": { \"skip\": \"Button: skip this step\" } }");

        Assert.Equal(0, Run("--target-languages", "el"));

        var context = Assert.Single(_deepl.Calls).Get("context");
        Assert.Contains("TaskRhythm planner", context);
        Assert.Contains("Button: skip this step", context);
    }

    [Fact]
    public void Translate_FilesGlob_TranslatesEveryFile()
    {
        _res.Write("values", "strings.xml", "<resources>\n    <string name=\"a\">This is the first sample sentence</string>\n</resources>");
        _res.Write("values", "extra.xml", "<resources>\n    <string name=\"b\">This is the second sample sentence</string>\n</resources>");
        _res.Write("values-fr", "strings.xml", "<resources>\n</resources>");

        Assert.Equal(0, Run("--files", "*.xml", "--source-language", "en"));

        Assert.Contains("[FR]This is the first", _res.Read("values-fr", "strings.xml"));
        Assert.Contains("[FR]This is the second", _res.Read("values-fr", "extra.xml"));
    }

    [Fact]
    public void Translate_UnknownContextMode_Fails()
    {
        _res.WriteStrings(1);
        Assert.Equal(1, Run("--target-languages", "de", "--context-mode", "sometimes"));
    }

    [Fact]
    public void FormatProgress_ShowsDoneTotalCharactersRequestsAndEta()
    {
        var line = TranslateCommand.FormatProgress(new LanguageProgress(
            "el", Done: 200, Total: 846, CharactersSent: 12345, Requests: 4, Failed: 0, Elapsed: TimeSpan.FromSeconds(20)));

        Assert.Equal("200/846 texts · 12,345 chars · 4 req · ETA 1:04", line);
    }
}
