// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LocalizationManager.Commands;
using LocalizationManager.Tests.UnitTests.Translation;
using Spectre.Console;
using Spectre.Console.Cli;
using Xunit;

namespace LocalizationManager.Tests.IntegrationTests;

/// <summary>
/// Tests that run `lrm translate` share the static TranslateCommand.ProviderFactoryOverride, and
/// some capture the process-wide console, so they run on their own.
/// </summary>
[CollectionDefinition("TranslateCommand", DisableParallelization = true)]
public sealed class TranslateCommandCollection { }

/// <summary>
/// What `lrm translate` reports at the end: texts left untranslated (failures) and texts that
/// came back the same as the source, both by key.
/// </summary>
[Collection("TranslateCommand")]
public class TranslateCommandReportTests : IDisposable
{
    private readonly AndroidResFixture _res = new();
    private readonly FakeDeepLHandler _deepl = new()
    {
        Translate = (text, target, _) => text == "paused" ? "paused" : $"[{target}]{text}"
    };

    public TranslateCommandReportTests()
    {
        TranslateCommand.ProviderFactoryOverride = (_, _) => FakeDeepLHandler.CreateProvider(_deepl);
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="paused">paused</string>
                <string name="hello">Hello</string>
            </resources>
            """);
    }

    public void Dispose()
    {
        TranslateCommand.ProviderFactoryOverride = null;
        _res.Dispose();
    }

    private string[] Args(params string[] extra) => new[]
    {
        "--path", _res.ResPath, "--provider", "deepl", "--target-languages", "it", "--source-language", "en",
        "--no-backup", "--no-cache"
    }.Concat(extra).ToArray();

    [Fact]
    public void Json_ListsPossiblyUntranslatedTextsByKey()
    {
        var output = new StringWriter();
        var original = Console.Out;
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, new CommandApp<TranslateCommand>().Run(Args("--format", "json")));
        }
        finally
        {
            Console.SetOut(original);
        }

        using var json = JsonDocument.Parse(output.ToString());
        var item = Assert.Single(json.RootElement.GetProperty("possiblyUntranslated").EnumerateArray());
        Assert.Equal("paused", item.GetProperty("key").GetString());
        Assert.Equal("it", item.GetProperty("language").GetString());
        Assert.Equal("strings.xml", item.GetProperty("file").GetString());
        Assert.Equal("paused", item.GetProperty("text").GetString());
    }

    [Fact]
    public void Table_ListsPossiblyUntranslatedTextsByKey()
    {
        var output = new StringWriter();
        var original = AnsiConsole.Console;
        AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Out = new AnsiConsoleOutput(output),
            Ansi = AnsiSupport.No,
            Interactive = InteractionSupport.No
        });
        AnsiConsole.Console.Profile.Width = 200; // no wrapping: the result must not depend on the terminal width
        try
        {
            Assert.Equal(0, new CommandApp<TranslateCommand>().Run(Args()));
        }
        finally
        {
            AnsiConsole.Console = original;
        }

        // On GitHub Actions Spectre emits colour codes even with Ansi = No: compare the plain text
        var text = System.Text.RegularExpressions.Regex.Replace(output.ToString(), @"\x1b\[[0-9;]*m", "");
        Assert.Contains("1 text(s) possibly untranslated", text);
        Assert.Contains("it strings.xml paused: \"paused\"", text);
    }

    [Fact]
    public void DoNotTranslateKeys_FromLrmJson_AreNotSent()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="date_long">EEEE d MMMM yyyy</string>
                <string name="hello">Hello</string>
            </resources>
            """);
        File.WriteAllText(Path.Combine(_res.ResPath, "lrm.json"),
            """{ "Translation": { "DoNotTranslateKeys": ["date_*"] } }""");

        var output = new StringWriter();
        var original = Console.Out;
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, new CommandApp<TranslateCommand>().Run(Args("--format", "json")));
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.DoesNotContain(_deepl.Calls.SelectMany(c => c.Texts), t => t.Contains("yyyy"));
        Assert.DoesNotContain("date_long", _res.Read("values-it", "strings.xml"));
    }

    [Fact]
    public void ReuseFrom_FillsIdenticalTextsFromAnotherSetAndReportsThem()
    {
        var web = Path.Combine(Path.GetDirectoryName(_res.ResPath)!, "web");
        Directory.CreateDirectory(web);
        File.WriteAllText(Path.Combine(web, "WebStrings.resx"),
            UnitTests.Translation.ResxTranslationTests.Header + UnitTests.Translation.ResxTranslationTests.Data("Hi", "Hello") + "</root>\n");
        File.WriteAllText(Path.Combine(web, "WebStrings.it.resx"),
            UnitTests.Translation.ResxTranslationTests.Header + UnitTests.Translation.ResxTranslationTests.Data("Hi", "Ciao") + "</root>\n");

        var output = new StringWriter();
        var original = Console.Out;
        Console.SetOut(output);
        try
        {
            Assert.Equal(0, new CommandApp<TranslateCommand>().Run(Args("--reuse-from", web, "--format", "json")));
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.DoesNotContain("Hello", _deepl.Calls.SelectMany(c => c.Texts));
        Assert.Contains("<string name=\"hello\">Ciao</string>", _res.Read("values-it", "strings.xml"));
        using var json = JsonDocument.Parse(output.ToString());
        Assert.Equal(1, json.RootElement.GetProperty("languages")[0].GetProperty("reused").GetInt32());
    }
}
