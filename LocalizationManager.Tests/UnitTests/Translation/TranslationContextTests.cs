// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class TranslationContextTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private const string Source = """
        <resources>
            <!-- Onboarding: button that skips the remaining intro screens -->
            <string name="onboarding_skip">Skip</string>
            <string name="calendar_today">Today</string>
            <string name="pro_prompt">Are you a pro?</string>
            <string name="intro_long">Plan your week in a few minutes and let the app remind you at the right time.</string>
            <string name="intro_long_2">Your tasks are stored on this device and are never uploaded anywhere else.</string>
        </resources>
        """;

    private async Task<FakeDeepLHandler> Run(ContextMode mode, TranslationContextFile? file = null)
    {
        _res.Write("values", "onboarding.xml", Source);
        var handler = new FakeDeepLHandler();
        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(
            new[] { _res.Set("onboarding.xml") },
            new TranslationJobOptions
            {
                SourceLanguage = "en",
                TargetLanguages = new[] { "el" },
                CreateBackups = false,
                ContextMode = mode,
                ContextFile = file
            });
        return handler;
    }

    private static DeepLCall CallFor(FakeDeepLHandler handler, string text)
        => handler.Calls.Single(c => c.Texts.Contains(text));

    [Fact]
    public async Task Auto_ShortAndCommentedStrings_GetTheirOwnContext()
    {
        var project = new TranslationContextFile
        {
            Project = "TaskRhythm is a friendly daily planner.",
            Keys = { ["pro_prompt"] = "Asks whether the user is an experienced (power) user of the app" }
        };

        var handler = await Run(ContextMode.Auto, project);

        var skip = CallFor(handler, "Skip").Get("context")!;
        Assert.Contains("TaskRhythm is a friendly daily planner.", skip);
        Assert.Contains("\"onboarding.xml\"", skip);
        Assert.Contains("\"onboarding_skip\" (onboarding skip)", skip);
        Assert.Contains("Developer note: Onboarding: button that skips the remaining intro screens", skip);

        var today = CallFor(handler, "Today").Get("context")!;
        Assert.Contains("\"calendar_today\"", today);
        Assert.DoesNotContain("Developer note", today);

        var pro = CallFor(handler, "Are you a pro?").Get("context")!;
        Assert.Contains("experienced (power) user", pro);

        // Long sentences share one request with the file-level context only
        var longCall = CallFor(handler, "Plan your week in a few minutes and let the app remind you at the right time.");
        Assert.Equal(2, longCall.Texts.Count);
        Assert.DoesNotContain("String resource key", longCall.Get("context"));
        Assert.Contains("\"onboarding.xml\"", longCall.Get("context"));
        Assert.Equal(4, handler.Calls.Count);
    }

    [Fact]
    public async Task FileMode_SendsEverythingInOneBatch()
    {
        var handler = await Run(ContextMode.File);
        var call = Assert.Single(handler.Calls);
        Assert.Equal(5, call.Texts.Count);
        Assert.Contains("onboarding.xml", call.Get("context"));
    }

    [Fact]
    public async Task AlwaysMode_OneRequestPerKey_OffMode_NoContext()
    {
        Assert.Equal(5, (await Run(ContextMode.Always)).Calls.Count);

        var off = await Run(ContextMode.Off);
        Assert.All(off.Calls, c => Assert.Null(c.Get("context")));
    }

    [Fact]
    public void ContextFile_LoadsJsonAndPlainText()
    {
        var dir = Path.GetDirectoryName(_res.ResPath)!;
        var json = Path.Combine(dir, "lrm-context.json");
        File.WriteAllText(json, """
            {
              // comments are allowed
              "project": "Habit tracker",
              "keys": { "done": "Button: mark the task as completed" },
            }
            """);
        var txt = Path.Combine(dir, "context.txt");
        File.WriteAllText(txt, "Plain description\n");

        var loaded = TranslationContextFile.Load(json);
        Assert.Equal("Habit tracker", loaded.Project);
        Assert.Equal("Button: mark the task as completed", loaded.Keys["done"]);
        Assert.Equal("Plain description", TranslationContextFile.Load(txt).Project);
    }

    [Fact]
    public void UserComment_StripsInternalMarkers()
    {
        Assert.Null(TranslationContextBuilder.UserComment("[translatable=false]"));
        Assert.Equal("Shown on home", TranslationContextBuilder.UserComment("Shown on home | [string-array:units]"));
    }
}
