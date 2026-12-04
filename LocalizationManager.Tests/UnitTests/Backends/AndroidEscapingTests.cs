// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License

using LocalizationManager.Core.Backends.Android;
using LocalizationManager.Core.Models;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Backends;

public class AndroidEscapingTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lrm-esc-" + Guid.NewGuid().ToString("N"));

    public AndroidEscapingTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    private LanguageInfo Lang() => new()
    {
        BaseName = "strings", Code = "", Name = "Default", IsDefault = true,
        FilePath = Path.Combine(_dir, "strings.xml")
    };

    private string WriteEntries(params ResourceEntry[] entries)
    {
        new AndroidResourceWriter().Write(new ResourceFile { Language = Lang(), Entries = entries.ToList() });
        return File.ReadAllText(Lang().FilePath);
    }

    private ResourceFile ReadXml(string body)
    {
        File.WriteAllText(Lang().FilePath, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + body);
        return new AndroidResourceReader().Read(Lang());
    }

    [Theory]
    [InlineData("Don't stop", @"Don\'t stop")]
    [InlineData("Say \"hi\"", "Say \\\"hi\\\"")]
    [InlineData("@home", @"\@home")]
    [InlineData("?attr", @"\?attr")]
    [InlineData("Email me@example.com?", "Email me@example.com?")]
    [InlineData("Line\nbreak", @"Line\nbreak")]
    [InlineData(@"C:\path", @"C:\\path")]
    [InlineData(" padded ", @"\u0020padded\u0020")]
    [InlineData("a  b", @"a \u0020b")]
    public void Escape_ProducesAaptSafeText(string value, string expected)
    {
        Assert.Equal(expected, AndroidStringEscaper.Escape(value));
    }

    [Theory]
    [InlineData(@"Don\'t", "Don't")]
    [InlineData(@"Path \\n stays", @"Path \n stays")]
    [InlineData(@"Tab\there", "Tab\there")]
    [InlineData(@"\u00A0nbsp", "\u00A0nbsp")]
    [InlineData("\"Quoted 'apostrophe'\"", "Quoted 'apostrophe'")]
    [InlineData(@"\@ref \?attr", "@ref ?attr")]
    public void Unescape_SinglePass(string raw, string expected)
    {
        Assert.Equal(expected, AndroidStringEscaper.Unescape(raw));
    }

    [Theory]
    [InlineData("It's \"great\"")]
    [InlineData("@string/not_a_reference")]
    [InlineData("?question first")]
    [InlineData("Backslash \\ and \\n literal")]
    [InlineData("Multi\nline\ttext")]
    [InlineData("  spaced  out  ")]
    [InlineData("100% sure & <ok>")]
    [InlineData("Ελληνικά: «Δεν» ’quote’")]
    public void WriteThenRead_RoundTripsPlainText(string value)
    {
        WriteEntries(new ResourceEntry { Key = "k", Value = value });
        var back = new AndroidResourceReader().Read(Lang()).Entries.Single();
        Assert.Equal(value, back.Value);
    }

    [Fact]
    public void Writer_EscapesApostrophesQuotesAndLeadingAt()
    {
        var xml = WriteEntries(
            new ResourceEntry { Key = "a", Value = "Don't" },
            new ResourceEntry { Key = "b", Value = "\"x\"" },
            new ResourceEntry { Key = "c", Value = "@x" },
            new ResourceEntry { Key = "d", Value = "Why?" });

        Assert.Contains(@"<string name=""a"">Don\'t</string>", xml);
        Assert.Contains(@"<string name=""b"">\""x\""</string>", xml);
        Assert.Contains(@"<string name=""c"">\@x</string>", xml);
        Assert.Contains(@"<string name=""d"">Why?</string>", xml);
    }

    [Fact]
    public void ReadThenWrite_KeepsInlineMarkupAndXliff()
    {
        var file = ReadXml("""
            <resources xmlns:xliff="urn:oasis:names:tc:xliff:document:1.2">
                <string name="bold">Tap <b>Start</b> to begin, it's easy</string>
                <string name="wait">Wait <xliff:g id="minutes" example="5">%1$d</xliff:g> min</string>
                <string name="link">Read <a href="https://example.com/terms">the terms</a> &amp; more</string>
            </resources>
            """);

        new AndroidResourceWriter().Write(file);
        var xml = File.ReadAllText(Lang().FilePath);

        Assert.Contains(@"<string name=""bold"">Tap <b>Start</b> to begin, it\'s easy</string>", xml);
        Assert.Contains(@"<xliff:g id=""minutes"" example=""5"">%1$d</xliff:g>", xml);
        Assert.Contains(@"xmlns:xliff=""urn:oasis:names:tc:xliff:document:1.2""", xml);
        Assert.Contains(@"<a href=""https://example.com/terms"">the terms</a> &amp; more", xml);
        Assert.DoesNotContain("&lt;b&gt;", xml);

        // Second round trip is stable
        var again = new AndroidResourceReader().Read(Lang());
        Assert.Equal(file.Entries.Select(e => e.Value), again.Entries.Select(e => e.Value));
    }

    [Fact]
    public void Plurals_AreEscapedToo()
    {
        var xml = WriteEntries(new ResourceEntry
        {
            Key = "tasks",
            IsPlural = true,
            Value = "%d tasks",
            PluralForms = new Dictionary<string, string> { ["one"] = "One task's left", ["other"] = "%d tasks' left" }
        });

        Assert.Contains(@"<item quantity=""one"">One task\'s left</item>", xml);
        Assert.Contains(@"<item quantity=""other"">%d tasks\' left</item>", xml);
    }
}
