// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Runtime.CompilerServices;

namespace LocalizationManager.Core.Translation.Providers;

/// <summary>
/// How DeepL requests are retried after a rate limit (HTTP 429) or overload (503, 529).
/// </summary>
public sealed class DeepLRetryPolicy
{
    /// <summary>Default number of retries after the first attempt.</summary>
    public const int DefaultMaxRetries = 5;

    /// <summary>Retries after the first attempt; 0 disables retrying.</summary>
    public int MaxRetries { get; init; } = DefaultMaxRetries;

    /// <summary>Delay before the first retry; doubled for each further retry.</summary>
    public TimeSpan BaseDelay { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Upper bound for a single wait (also caps Retry-After).</summary>
    public TimeSpan MaxDelay { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Waits between attempts (replaceable in tests).</summary>
    public Func<TimeSpan, CancellationToken, Task> Delay { get; init; } = Task.Delay;
}

/// <summary>
/// Records the Retry-After header of throttled responses for the request that is running in the
/// current async flow (the DeepL SDK does not expose response headers).
/// </summary>
internal sealed class RetryAfterRecorder : DelegatingHandler
{
    private static readonly AsyncLocal<StrongBox<TimeSpan?>?> Current = new();

    public RetryAfterRecorder(HttpMessageHandler inner) : base(inner) { }

    /// <summary>Starts recording for the calling flow; read the result from the returned box.</summary>
    public static StrongBox<TimeSpan?> Begin()
    {
        var box = new StrongBox<TimeSpan?>();
        Current.Value = box;
        return box;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var response = await base.SendAsync(request, cancellationToken);
        if (Current.Value is { } box)
        {
            box.Value = Parse(response.Headers.RetryAfter);
        }
        return response;
    }

    private static TimeSpan? Parse(System.Net.Http.Headers.RetryConditionHeaderValue? header)
    {
        if (header?.Delta is { } delta)
        {
            return delta;
        }
        if (header?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }
        return null;
    }
}
