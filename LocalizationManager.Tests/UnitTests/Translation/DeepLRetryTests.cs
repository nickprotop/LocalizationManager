// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Linq;
using System.Threading.Tasks;
using LocalizationManager.Core.Translation;
using LocalizationManager.Core.Translation.Jobs;
using LocalizationManager.Core.Translation.Providers;
using Xunit;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Rate limits (429) and overload (503, 529) retry the batch with backoff instead of aborting the run.
/// </summary>
public class DeepLRetryTests : IDisposable
{
    private readonly AndroidResFixture _res = new();

    public void Dispose() => _res.Dispose();

    private static TranslationJobOptions Options() => new()
    {
        SourceLanguage = "en",
        TargetLanguages = new[] { "it" },
        CreateBackups = false
    };

    [Theory]
    [InlineData(429)]
    [InlineData(503)]
    [InlineData(529)]
    public async Task RunAsync_TransientError_RetriesTheBatchAndCompletes(int status)
    {
        _res.WriteStrings(120);
        var handler = new FakeDeepLHandler();
        handler.TransientErrors.Enqueue((status, null));
        handler.TransientErrors.Enqueue((status, null));

        var result = await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler))
            .RunAsync(new[] { _res.Set() }, Options());

        Assert.Equal(120, result.Languages[0].Translated);
        Assert.Equal(2, handler.RetryDelays.Count);
        Assert.Contains("[IT]Text number 119", _res.Read("values-it", "strings.xml"));
    }

    [Fact]
    public async Task RunAsync_Retries_UseExponentialBackoffWithJitter()
    {
        _res.WriteStrings(1);
        var handler = new FakeDeepLHandler();
        for (var i = 0; i < 4; i++)
        {
            handler.TransientErrors.Enqueue((429, null));
        }

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() }, Options());

        var delays = handler.RetryDelays.ToList();
        Assert.Equal(4, delays.Count);
        var policy = new DeepLRetryPolicy();
        for (var attempt = 0; attempt < delays.Count; attempt++)
        {
            var exponential = TimeSpan.FromTicks(policy.BaseDelay.Ticks << attempt);
            Assert.InRange(delays[attempt], exponential, exponential + policy.BaseDelay);
        }
    }

    [Fact]
    public async Task RunAsync_RetryAfterHeader_IsHonoured()
    {
        _res.WriteStrings(1);
        var handler = new FakeDeepLHandler();
        handler.TransientErrors.Enqueue((429, "17"));

        await new TranslationJobRunner(FakeDeepLHandler.CreateProvider(handler)).RunAsync(new[] { _res.Set() }, Options());

        Assert.Equal(TimeSpan.FromSeconds(17), Assert.Single(handler.RetryDelays));
    }

    [Fact]
    public async Task RunAsync_StillFailingAfterMaxRetries_FailsAndKeepsEarlierBatches()
    {
        _res.WriteStrings(120);
        var handler = new FakeDeepLHandler();
        var provider = FakeDeepLHandler.CreateProvider(handler, maxRetries: 2);
        var runner = new TranslationJobRunner(provider);

        // The first two batches succeed; from then on every attempt is rejected
        var sync = new SynchronousProgress(p =>
        {
            if (p.Done == 100 && handler.TransientErrors.IsEmpty)
            {
                for (var i = 0; i < 10; i++)
                {
                    handler.TransientErrors.Enqueue((429, null));
                }
            }
        });

        var ex = await Assert.ThrowsAsync<TranslationException>(() => runner.RunAsync(new[] { _res.Set() }, Options(), sync));

        Assert.Equal(TranslationErrorCode.RateLimitExceeded, ex.ErrorCode);
        Assert.Equal(2, handler.RetryDelays.Count);
        Assert.Equal(3 + 2, handler.Calls.Count); // 2 good batches, then 1 attempt + 2 retries
        var saved = _res.Read("values-it", "strings.xml");
        Assert.Contains("[IT]Text number 99", saved);
        Assert.DoesNotContain("Text number 100", saved);
    }

    [Fact]
    public void RetryPolicy_DefaultsToFiveRetries()
        => Assert.Equal(5, new DeepLRetryPolicy().MaxRetries);

    private sealed class SynchronousProgress : IProgress<LanguageProgress>
    {
        private readonly Action<LanguageProgress> _report;
        public SynchronousProgress(Action<LanguageProgress> report) => _report = report;
        public void Report(LanguageProgress value) => _report(value);
    }
}
