// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Problems found translating an Android app into Italian with DeepL: protected terms dropped in
/// batches, straight quotes, and texts that came back untranslated.
/// </summary>
public class TranslationQualityTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options(params string[] terms) => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "it" },
        CreateBackups = false,
        DoNotTranslateTerms = terms,
        ContextMode = ContextMode.File // one batch for all texts
    };

    private void WriteProStrings() => _res.Write("values", "strings.xml", """
        <resources>
            <string name="pro_needed">Pro is needed to sync</string>
            <string name="pro_moves">The board moves out without Pro</string>
            <string name="pro_moving">Moving it needs Pro</string>
            <string name="hello">Hello</string>
        </resources>
        """);

    // --- 4. doNotTranslate terms ------------------------------------------------------------

    [Fact]
    public async Task RunAsync_TermDroppedInABatch_IsRetriedOnItsOwnAndWritten()
    {
        WriteProStrings();
        // DeepL drops the protected term when several texts share a request, keeps it alone
        var handler = new FakeDeepLHandler
        {
            Translate = (text, target, call) => call.Texts.Count > 1
                ? $"[{target}]" + text.Replace("<x>Pro</x>", "")
                : $"[{target}]" + text
        };

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options("Pro"));

        Assert.Empty(result.Failures);
        Assert.Equal(4, result.Languages[0].Translated);
        var singles = handler.Calls.Where(c => c.Texts.Count == 1).SelectMany(c => c.Texts).ToList();
        Assert.Equal(3, singles.Count);
        Assert.All(singles, t => Assert.Contains("<x>Pro</x>", t));

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains("[IT]Pro is needed to sync", it);
        Assert.Contains("[IT]Moving it needs Pro", it);
    }

    [Fact]
    public async Task RunAsync_TermStillDroppedOnItsOwn_IsReportedByKeyAfterOneRetry()
    {
        WriteProStrings();
        var handler = new FakeDeepLHandler
        {
            Translate = (text, target, _) => $"[{target}]" + text.Replace("<x>Pro</x>", "")
        };

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options("Pro"));

        Assert.Equal(new[] { "pro_moves", "pro_moving", "pro_needed" }, result.Failures.Select(f => f.Key).OrderBy(k => k));
        Assert.All(result.Failures, f => Assert.Contains("'Pro' expected 1×, found 0×", f.Reason));
        Assert.Equal(3, handler.Calls.Count(c => c.Texts.Count == 1)); // exactly one retry each
        Assert.DoesNotContain("pro_", _res.Read("values-it", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_FailedTranslation_IsNotCached()
    {
        WriteProStrings();
        using var cache = new TranslationCache();
        cache.Clear();
        var dropping = new FakeDeepLHandler
        {
            Translate = (text, target, _) => $"[{target}]" + text.Replace("<x>Pro</x>", "")
        };
        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(dropping), cache)
            .RunAsync(new[] { _res.Set() }, Options("Pro"));

        var handler = new FakeDeepLHandler();
        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler), cache)
            .RunAsync(new[] { _res.Set() }, Options("Pro"));

        Assert.Empty(result.Failures);
        Assert.Equal(3, handler.Calls.Sum(c => c.Texts.Count));
    }

    // --- 5d. quotes ---------------------------------------------------------------------------

    private static readonly Regex UnescapedQuote = new(@"(?<!\\)['""]");

    private static string Texts(string xml)
        => string.Concat(Regex.Matches(xml, @"<string name=""[^""]+"">(.*?)</string>").Select(m => m.Groups[1].Value));

    [Fact]
    public async Task RunAsync_StraightQuotesFromDeepL_AreEscaped()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="ready">The app is ready</string>
                <string name="bold">Tap <b>Start</b> now</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler
        {
            Translate = (text, _, _) => text.StartsWith("The")
                ? "L'app è \"pronta\""
                : "Tocca <x>&lt;b&gt;</x>l'avvio \"ora\"<x>&lt;/b&gt;</x> adesso"
        };

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() }, Options());

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains(@"L\'app è \""pronta\""", it);
        Assert.Contains(@"<b>l\'avvio \""ora\""</b>", it);
        Assert.DoesNotMatch(UnescapedQuote, Texts(it));
    }

    [Fact]
    public async Task RunAsync_TargetUsingTypographicQuotes_ConvertsStraightQuotes()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="intro">The “Inbox” is yours</string>
                <string name="ready">The app is ready</string>
                <string name="bold">Tap <b>Start</b> now</string>
            </resources>
            """);
        _res.Write("values-it", "strings.xml", """
            <resources>
                <string name="intro">L’“Inbox” è tua</string>
            </resources>
            """);
        var handler = new FakeDeepLHandler
        {
            Translate = (text, _, _) => text.StartsWith("The")
                ? "L'app è \"pronta\""
                : "Tocca <x>&lt;b&gt;</x>l'avvio \"ora\"<x>&lt;/b&gt;</x> adesso"
        };

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() }, Options());

        var it = _res.Read("values-it", "strings.xml");
        Assert.Contains("L’app è “pronta”", it);
        Assert.Contains("<b>l’avvio “ora”</b>", it);
        Assert.DoesNotMatch(UnescapedQuote, Texts(it));
    }

    // --- 5e. possibly untranslated ------------------------------------------------------------

    [Fact]
    public async Task RunAsync_TargetsEqualToTheSource_AreReportedAsPossiblyUntranslated()
    {
        _res.Write("values", "strings.xml", """
            <resources>
                <string name="invite_expires">invited · expires %1$s</string>
                <string name="paused">paused</string>
                <string name="late">late</string>
                <string name="pro_badge">Pro</string>
                <string name="size_x">x</string>
                <string name="hello">Hello</string>
                <plurals name="days">
                    <item quantity="one">%d day</item>
                    <item quantity="other">%d days</item>
                </plurals>
            </resources>
            """);
        var handler = new FakeDeepLHandler
        {
            Translate = (text, target, _) => text switch
            {
                "Hello" => "Ciao",
                "<x>%d</x> day" => "<x>%d</x> giorno",
                "<x>%d</x> days" => "<x>%d</x> days",
                _ => text
            }
        };

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options("Pro"));

        Assert.Equal(
            new[] { "days [many]", "days [other]", "invite_expires", "late", "paused" }, // Italian "many" uses the "other" text
            result.PossiblyUntranslated.Select(p => p.PluralCategory == null ? p.Key : $"{p.Key} [{p.PluralCategory}]").OrderBy(k => k));
        Assert.All(result.PossiblyUntranslated, p => Assert.Equal("it", p.Language));
        // Still written: it is a hint, not an error
        Assert.Contains(">paused<", _res.Read("values-it", "strings.xml"));
        Assert.Empty(result.Failures);
    }
}
