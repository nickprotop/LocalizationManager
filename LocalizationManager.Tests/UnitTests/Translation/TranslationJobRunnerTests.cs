// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class TranslationJobRunnerTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options(params string[] languages) => new()
    {
        SourceLanguage = "en",
        TargetLanguages = languages,
        CreateBackups = false,
        Overwrite = false
    };

    [Fact]
    public async Task RunAsync_846Texts4Languages_Sends17RequestsPerLanguage()
    {
        _res.WriteStrings(846);
        var handler = new FakeDeepLHandler();
        var runner = new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler));

        var result = await runner.RunAsync(new[] { _res.Set() }, Options("el", "de", "es", "fr"));

        // 846 = 16 * 50 + 46 → 17 requests per language
        Assert.Equal(68, handler.Calls.Count);
        Assert.All(handler.Calls, c => Assert.True(c.Texts.Count <= 50));
        Assert.All(result.Languages, s =>
        {
            Assert.Equal(846, s.Translated);
            Assert.Equal(17, s.Requests);
        });
        Assert.Contains("[EL]Text number 845", _res.Read("values-el", "strings.xml"));
        Assert.Contains("[FR]Text number 0", _res.Read("values-fr", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_LanguagesRunInParallel_UpToConfiguredLimit()
    {
        _res.WriteStrings(10);
        var handler = new FakeDeepLHandler { Delay = TimeSpan.FromMilliseconds(150) };
        var runner = new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler));

        var options = new TranslationJobOptions
        {
            SourceLanguage = "en",
            TargetLanguages = new[] { "el", "de", "es", "fr" },
            CreateBackups = false,
            MaxParallelLanguages = 2
        };
        await runner.RunAsync(new[] { _res.Set() }, options);

        Assert.Equal(2, handler.MaxConcurrent);
    }

    [Fact]
    public async Task RunAsync_BatchSizeOption_ControlsTextsPerRequest()
    {
        _res.WriteStrings(25);
        var handler = new FakeDeepLHandler();
        var runner = new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler));

        var options = new TranslationJobOptions
        {
            SourceLanguage = "en",
            TargetLanguages = new[] { "de" },
            CreateBackups = false,
            BatchSize = 10
        };
        await runner.RunAsync(new[] { _res.Set() }, options);

        Assert.Equal(new[] { 10, 10, 5 }, handler.Calls.Select(c => c.Texts.Count).ToArray());
    }

    [Fact]
    public async Task RunAsync_ReportsProgressPerLanguage()
    {
        _res.WriteStrings(120);
        var handler = new FakeDeepLHandler();
        var runner = new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler));
        var reports = new ConcurrentBag<LanguageProgress>();

        await runner.RunAsync(new[] { _res.Set() }, Options("de", "fr"), new SyncProgress(reports.Add));

        foreach (var lang in new[] { "de", "fr" })
        {
            var mine = reports.Where(r => r.Language == lang).OrderBy(r => r.Done).ToList();
            Assert.Equal(new[] { 0, 50, 100, 120 }, mine.Select(r => r.Done).ToArray());
            Assert.All(mine, r => Assert.Equal(120, r.Total));
            var last = mine.Last();
            Assert.Equal(3, last.Requests);
            Assert.Equal(Enumerable.Range(0, 120).Sum(i => $"Text number {i} for the sample".Length), last.CharactersSent);
            Assert.Equal(TimeSpan.Zero, last.Eta);
        }
    }

    [Fact]
    public void LanguageProgress_Eta_ExtrapolatesFromElapsed()
    {
        var p = new LanguageProgress("de", Done: 100, Total: 400, CharactersSent: 0, Requests: 2, Failed: 0,
            Elapsed: TimeSpan.FromSeconds(10));
        Assert.Equal(TimeSpan.FromSeconds(30), p.Eta);
        Assert.Null((p with { Done = 0 }).Eta);
    }

    internal sealed class SyncProgress : IProgress<LanguageProgress>
    {
        private readonly Action<LanguageProgress> _a;
        public SyncProgress(Action<LanguageProgress> a) => _a = a;
        public void Report(LanguageProgress value) => _a(value);
    }
}
