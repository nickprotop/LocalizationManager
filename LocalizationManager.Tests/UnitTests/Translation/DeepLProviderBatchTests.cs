// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

public class DeepLProviderBatchTests
{
    private static TranslationRequest Req(string text, string target = "de", string? context = null) => new()
    {
        SourceText = text,
        SourceLanguage = "en",
        TargetLanguage = target,
        Context = context
    };

    [Fact]
    public async Task TranslateBatchAsync_120Texts_Sends3RequestsOf50_50_20_InOrder()
    {
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler);
        var requests = Enumerable.Range(0, 120).Select(i => Req($"text {i}")).ToList();

        var responses = await provider.TranslateBatchAsync(requests);

        Assert.Equal(new[] { 50, 50, 20 }, handler.Calls.Select(c => c.Texts.Count).ToArray());
        Assert.Equal(120, responses.Count);
        for (var i = 0; i < 120; i++)
        {
            Assert.Equal($"[DE]text {i}", responses[i].TranslatedText);
        }
    }

    [Fact]
    public async Task TranslateBatchAsync_RateLimiterCountsRequestsNotTexts()
    {
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler);

        await provider.TranslateBatchAsync(Enumerable.Range(0, 100).Select(i => Req($"t{i}")));

        Assert.Equal(2, provider.RequestsSent);
    }

    [Fact]
    public async Task TranslateBatchAsync_ConfiguredBatchSize_IsRespected()
    {
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler, maxTextsPerRequest: 10);

        await provider.TranslateBatchAsync(Enumerable.Range(0, 25).Select(i => Req($"t{i}")));

        Assert.Equal(new[] { 10, 10, 5 }, handler.Calls.Select(c => c.Texts.Count).ToArray());
    }

    [Fact]
    public async Task TranslateBatchAsync_DifferentTargetsOrContexts_AreSentSeparately()
    {
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler);

        var responses = await provider.TranslateBatchAsync(new[]
        {
            Req("a", "de"), Req("b", "fr"), Req("c", "de"), Req("d", "de", context: "Button label")
        });

        Assert.Equal(3, handler.Calls.Count);
        Assert.Equal(new[] { "[DE]a", "[FR]b", "[DE]c", "[DE]d" }, responses.Select(r => r.TranslatedText));
    }

    [Fact]
    public void Provider_WithBatchSizeAboveApiLimit_IsClampedTo50()
    {
        var provider = FakeDeepLHandler.CreateProvider(new FakeDeepLHandler(), maxTextsPerRequest: 500);
        Assert.Equal(50, provider.MaxTextsPerRequest);
    }
}
