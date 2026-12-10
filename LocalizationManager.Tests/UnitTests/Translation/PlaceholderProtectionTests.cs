// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation.Jobs;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class PlaceholderProtectorTests
{
    private readonly PlaceholderProtector _p = new();

    [Theory]
    [InlineData("Hello %1$s, you have %2$d tasks", new[] { "%1$s", "%2$d" })]
    [InlineData("Progress: %d%%", new[] { "%d%%" })]         // the literal percent is glued to the number
    [InlineData("Progress: %d %%", new[] { "%d", "%%" })]
    [InlineData("%.1f km", new[] { "%.1f" })]
    [InlineData("Hi %@", new[] { "%@" })]
    [InlineData("Line one\nLine two", new[] { "\n" })]
    [InlineData(@"Literal \n and \' escapes", new[] { @"\n", @"\'" })]
    [InlineData("Tap <b>Start</b> now", new[] { "<b>", "</b>" })]
    [InlineData("<a href=\"https://x.y\">link</a>", new[] { "<a href=\"https://x.y\">", "</a>" })]
    [InlineData("Wait <xliff:g id=\"count\" example=\"3\">%1$d</xliff:g> min", new[] { "<xliff:g id=\"count\" example=\"3\">%1$d</xliff:g>" })]
    [InlineData("Tom &amp; Jerry", new[] { "&amp;" })]
    [InlineData("{0} of {1} and {name} {{count}} ${total}", new[] { "{0}", "{1}", "{name}", "{{count}}", "${total}" })]
    [InlineData("50% off today", new string[0])]
    public void FindTokens_DetectsPlaceholders(string text, string[] expected)
    {
        Assert.Equal(expected, _p.FindTokens(text).ToArray());
    }

    [Theory]
    [InlineData("Snooze (%1$ds)", new[] { "%1$ds" })]          // unit letter glued: seconds
    [InlineData("Size %1$dpx", new[] { "%1$dpx" })]
    [InlineData("%1$d%% done", new[] { "%1$d%%" })]            // glued percent
    [InlineData("Battery %1$d%", new[] { "%1$d%" })]
    [InlineData("Order #%1$d", new[] { "#%1$d" })]             // glued symbol before
    [InlineData("Ticket #{0} closed", new[] { "#{0}" })]
    [InlineData("%1$d%2$s", new[] { "%1$d", "%2$s" })]          // two placeholders stay two
    [InlineData("%1$d days left", new[] { "%1$d" })]            // a space separates
    [InlineData("%1$s's list", new[] { "%1$s" })]
    public void FindTokens_TextGluedToAPlaceholder_IsPartOfTheProtectedSpan(string text, string[] expected)
    {
        Assert.Equal(expected, _p.FindTokens(text).ToArray());
    }

    [Theory]
    [InlineData("%1$d days", "%1$de giorni", "'%1$d' became '%1$de'")]
    [InlineData("%1$d days", "%1$da giorni", "'%1$d' became '%1$da'")]
    [InlineData("Snooze (%1$ds)", "Posticipa (%1$d giorni)", "'%1$ds' became '%1$d'")]
    [InlineData("Ticket #{0} closed", "Ticket {0} chiuso", "'#{0}' became '{0}'")]
    public void Verify_GluedTextChanged_IsReported(string source, string translation, string reason)
    {
        var problem = _p.Verify(source, translation);

        Assert.NotNull(problem);
        Assert.Contains(reason, problem);
    }

    [Theory]
    [InlineData("Snooze (%1$ds)", "Posticipa (%1$ds)")]
    [InlineData("Ticket #{0} closed", "Ticket #{0} chiuso")]
    [InlineData("%1$dx faster", "%1$dx più veloce")]
    public void Verify_GluedTextKept_Passes(string source, string translation)
    {
        Assert.Null(_p.Verify(source, translation));
    }

    [Fact]
    public void Protect_GluedSpan_IsSentAsOneIgnoredTag()
    {
        Assert.Equal("Snooze (<x>%1$ds</x>)", _p.Protect("Snooze (%1$ds)"));
        Assert.Equal("Ticket <x>#{0}</x> closed", _p.Protect("Ticket #{0} closed"));
    }

    [Fact]
    public void Protect_WrapsTokensInIgnoredTags_AndEscapesText()
    {
        var xml = _p.Protect("Rock & <b>%1$s</b>\n");
        Assert.Equal("Rock &amp; <x>&lt;b&gt;</x><x>%1$s</x><x>&lt;/b&gt;</x><x>\n</x>", xml);
    }

    [Theory]
    [InlineData("Hello %1$s, you have %2$d tasks")]
    [InlineData("Tap <b>Start</b> & <i>go</i>\nnow 100%%")]
    [InlineData("Wait <xliff:g id=\"count\">%1$d</xliff:g> min &amp; more")]
    public void ProtectThenRestore_RoundTrips(string text)
    {
        Assert.Equal(text, _p.Restore(_p.Protect(text)));
    }

    [Fact]
    public void Restore_ForeignMarkup_ReturnsNull()
    {
        Assert.Null(_p.Restore("Hallo <b>Welt</b>"));
    }

    [Fact]
    public void Verify_SameTokensInAnyOrder_Passes()
    {
        Assert.Null(_p.Verify("%1$s sent %2$d files", "%2$d Dateien von %1$s gesendet"));
    }

    [Theory]
    [InlineData("%1$s and %2$s", "%1$s und", "'%2$s' expected 1×, found 0×")]
    [InlineData("%d tasks", "%d %d Aufgaben", "'%d' expected 1×, found 2×")]
    [InlineData("Done", "Fertig %s", "unexpected '%s'")]
    [InlineData("A\nB", "A B", "line break expected 1×, found 0×")]
    public void Verify_ChangedTokens_ReportsReason(string source, string translation, string reason)
    {
        Assert.Contains(reason, _p.Verify(source, translation));
    }

    [Fact]
    public void HasTranslatableContent_OnlyPlaceholders_IsFalse()
    {
        Assert.False(_p.HasTranslatableContent("%1$s / %2$s"));
        Assert.False(_p.HasTranslatableContent("%d%%"));
        Assert.True(_p.HasTranslatableContent("%d tasks"));
    }
}

public class PlaceholderProtectionJobTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "de" },
        CreateBackups = false
    };

    private void WriteSource() => _res.Write("values", "strings.xml", """
        <resources xmlns:xliff="urn:oasis:names:tc:xliff:document:1.2">
            <string name="greeting">Hello %1$s, you have %2$d tasks</string>
            <string name="ratio">%1$d / %2$d</string>
            <string name="percent">Done: %d%%</string>
            <string name="lines">First line\nSecond line</string>
        </resources>
        """);

    [Fact]
    public async Task RunAsync_SendsProtectedXmlWithIgnoredTags()
    {
        WriteSource();
        var handler = new FakeDeepLHandler();

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.All(handler.Calls, call =>
        {
            Assert.Equal("xml", call.Get("tag_handling"));
            Assert.Equal("x", call.Get("ignore_tags"));
        });
        var texts = handler.Calls.SelectMany(c => c.Texts).ToList();
        Assert.Contains("Hello <x>%1$s</x>, you have <x>%2$d</x> tasks", texts);
        // "%1$d / %2$d" has nothing to translate: not sent, copied as is
        Assert.DoesNotContain(texts, t => t.Contains(" / "));
        Assert.Equal(3, texts.Count);
        Assert.Equal(4, result.Languages[0].Translated);

        var de = _res.Read("values-de", "strings.xml");
        Assert.Contains("[DE]Hello %1$s, you have %2$d tasks", de);
        Assert.Contains(">%1$d / %2$d<", de);
        Assert.Contains("[DE]Done: %d%%", de);
        Assert.Contains(@"[DE]First line\nSecond line", de);
    }

    [Fact]
    public async Task RunAsync_TranslationLosesPlaceholder_IsReportedAndNotWritten()
    {
        WriteSource();
        // Simulate a provider that drops the second placeholder and the line break (also in the
        // retry, where the spaces next to a placeholder are inside its tag)
        var handler = new FakeDeepLHandler
        {
            Translate = (text, target, _) => Regex.Replace(text, "<x> *(%2\\$d|\n) *</x>", "")
        };

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Equal(2, result.Failures.Count);
        var greeting = result.Failures.Single(f => f.Key == "greeting");
        Assert.Contains("'%2$d' expected 1×, found 0×", greeting.Reason);
        Assert.Contains(result.Failures, f => f.Key == "lines" && f.Reason.Contains("line break"));
        Assert.Equal(2, result.Languages[0].Failed);

        var de = _res.Read("values-de", "strings.xml");
        Assert.DoesNotContain("greeting", de);
        Assert.DoesNotContain("name=\"lines\"", de);
        Assert.Contains("percent", de);
    }
}
