// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using DeepL;
using DeepL.Model;

namespace LocalizationManager.Core.Translation.Providers;

/// <summary>
/// Translation provider using DeepL API.
/// Batches up to <see cref="MaxTextsPerRequest"/> texts per HTTP request and applies the
/// rate limit per request (not per text).
/// </summary>
public class DeepLProvider : ITranslationProvider, ITranslationProviderFeatures
{
    /// <summary>DeepL accepts at most 50 texts per /v2/translate request.</summary>
    public const int ApiMaxTextsPerRequest = 50;

    /// <summary>Default requests per minute. DeepL does not publish a fixed limit; the SDK also
    /// retries 429 responses with exponential backoff.</summary>
    public const int DefaultRateLimitPerMinute = 300;

    /// <summary>DeepL rejects requests larger than 128 KiB; stay below that with some headroom.</summary>
    internal const int MaxRequestTextBytes = 100 * 1024;

    /// <summary>Tag used to wrap text that must not be translated.</summary>
    public const string ProtectedTagName = "x";

    private readonly string? _apiKey;
    private readonly DeepLClient? _translator;
    private readonly RateLimiter? _rateLimiter;
    private readonly DeepLRetryPolicy _retryPolicy;

    /// <summary>
    /// Creates a new DeepL provider.
    /// </summary>
    /// <param name="apiKey">The DeepL API key.</param>
    /// <param name="rateLimitRequestsPerMinute">Maximum HTTP requests per minute.</param>
    /// <param name="maxTextsPerRequest">Texts per request (1–50, default 50).</param>
    /// <param name="clientOptions">SDK options (server URL / HTTP client), mainly for tests.</param>
    /// <param name="retryPolicy">Retries after HTTP 429/503/529 (default: 5 retries with backoff).</param>
    public DeepLProvider(
        string? apiKey,
        int rateLimitRequestsPerMinute = DefaultRateLimitPerMinute,
        int maxTextsPerRequest = ApiMaxTextsPerRequest,
        DeepLClientOptions? clientOptions = null,
        DeepLRetryPolicy? retryPolicy = null)
    {
        _apiKey = apiKey;
        _retryPolicy = retryPolicy ?? new DeepLRetryPolicy();
        MaxTextsPerRequest = Math.Clamp(maxTextsPerRequest, 1, ApiMaxTextsPerRequest);

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            // Retries are done here (RetryAfterRecorder + DeepLRetryPolicy) rather than by the SDK,
            // so Retry-After is honoured and the number of retries is configurable.
            _translator = new DeepLClient(apiKey, clientOptions ?? CreateClientOptions(new SocketsHttpHandler()));
            _rateLimiter = new RateLimiter(rateLimitRequestsPerMinute > 0 ? rateLimitRequestsPerMinute : DefaultRateLimitPerMinute);
        }
    }

    /// <summary>
    /// SDK options that send requests through <paramref name="transport"/>.
    /// </summary>
    public static DeepLClientOptions CreateClientOptions(HttpMessageHandler transport, string? serverUrl = null)
    {
        var options = new DeepLClientOptions
        {
            MaximumNetworkRetries = 0,
            ClientFactory = () => new HttpClientAndDisposeFlag
            {
                HttpClient = new HttpClient(new RetryAfterRecorder(transport), disposeHandler: false),
                DisposeClient = true
            }
        };
        if (serverUrl != null)
        {
            options.ServerUrl = serverUrl;
        }
        return options;
    }

    /// <summary>Retries after HTTP 429/503/529 before a request fails.</summary>
    public int MaxRetries => _retryPolicy.MaxRetries;

    /// <inheritdoc />
    public string Name => "deepl";

    /// <inheritdoc />
    public int MaxTextsPerRequest { get; }

    /// <inheritdoc />
    public bool SupportsProtectedXml => true;

    /// <inheritdoc />
    public bool SupportsContext => true;

    /// <inheritdoc />
    public long RequestsSent => _rateLimiter?.AcquiredCount ?? 0;

    /// <inheritdoc />
    public bool IsConfigured() => !string.IsNullOrWhiteSpace(_apiKey);

    /// <inheritdoc />
    public int? GetRateLimit() => DefaultRateLimitPerMinute;

    /// <inheritdoc />
    public async Task<TranslationResponse> TranslateAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        var results = await TranslateChunkAsync(new[] { request }, cancellationToken);
        return results[0];
    }

    /// <inheritdoc />
    /// <remarks>
    /// Requests that share language pair, context, formality, glossary and tag handling are sent
    /// together, up to <see cref="MaxTextsPerRequest"/> texts per HTTP request. Responses are
    /// returned in request order.
    /// </remarks>
    public async Task<IReadOnlyList<TranslationResponse>> TranslateBatchAsync(
        IEnumerable<TranslationRequest> requests,
        CancellationToken cancellationToken = default)
    {
        var list = requests.ToList();
        var results = new TranslationResponse[list.Count];

        var groups = list
            .Select((request, index) => (request, index))
            .GroupBy(x => BatchKey.From(x.request));

        foreach (var group in groups)
        {
            foreach (var chunk in Chunk(group.ToList()))
            {
                var translated = await TranslateChunkAsync(chunk.Select(c => c.request).ToList(), cancellationToken);
                for (var i = 0; i < chunk.Count; i++)
                {
                    results[chunk[i].index] = translated[i];
                }
            }
        }

        return results;
    }

    /// <summary>
    /// Returns the account's character usage for the current billing period.
    /// </summary>
    public async Task<DeepLUsage> GetUsageAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        try
        {
            var usage = await _translator!.GetUsageAsync(cancellationToken);
            return new DeepLUsage(
                usage.Character?.Count,
                usage.Character?.Limit,
                usage.AnyCharacterLimitReached);
        }
        catch (Exception ex) when (ex is not TranslationException)
        {
            throw MapException(ex);
        }
    }

    /// <summary>
    /// Finds a glossary by name for the given pair, or creates it.
    /// DeepL glossaries are immutable, so the caller should encode the content (e.g. a hash) in the name.
    /// </summary>
    /// <returns>The glossary id.</returns>
    public async Task<string> EnsureGlossaryAsync(
        string name,
        string sourceLanguage,
        string targetLanguage,
        IReadOnlyDictionary<string, string> entries,
        CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        var source = NormalizeGlossaryLanguage(sourceLanguage);
        var target = NormalizeGlossaryLanguage(targetLanguage);

        try
        {
            await _rateLimiter!.WaitAsync(cancellationToken);
            var existing = await _translator!.ListGlossariesAsync(cancellationToken);
            var match = existing.FirstOrDefault(g =>
                g.Name == name &&
                g.SourceLanguageCode.Equals(source, StringComparison.OrdinalIgnoreCase) &&
                g.TargetLanguageCode.Equals(target, StringComparison.OrdinalIgnoreCase));
            if (match != null)
            {
                return match.GlossaryId;
            }

            await _rateLimiter.WaitAsync(cancellationToken);
            try
            {
                var created = await _translator.CreateGlossaryAsync(
                    name, source, target, new GlossaryEntries(entries), cancellationToken);
                return created.GlossaryId;
            }
            catch (QuotaExceededException ex)
            {
                throw await ExplainGlossaryRefusalAsync(name, ex, cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not TranslationException)
        {
            throw MapException(ex);
        }
    }

    /// <summary>Lists the glossaries on the DeepL account (lrm's and any others).</summary>
    public async Task<IReadOnlyList<DeepLGlossary>> ListGlossariesAsync(CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        try
        {
            var glossaries = await WithRetriesAsync(() => _translator!.ListGlossariesAsync(cancellationToken), cancellationToken);
            return glossaries.Select(ToGlossary).ToList();
        }
        catch (Exception ex) when (ex is not TranslationException)
        {
            throw MapException(ex);
        }
    }

    /// <summary>Deletes a glossary from the DeepL account.</summary>
    public async Task DeleteGlossaryAsync(string glossaryId, CancellationToken cancellationToken = default)
    {
        EnsureConfigured();
        try
        {
            await WithRetriesAsync(async () =>
            {
                await _translator!.DeleteGlossaryAsync(glossaryId, cancellationToken);
                return true;
            }, cancellationToken);
        }
        catch (Exception ex) when (ex is not TranslationException)
        {
            throw MapException(ex);
        }
    }

    private static DeepLGlossary ToGlossary(GlossaryInfo g) => new(
        g.GlossaryId, g.Name, g.SourceLanguageCode.ToLowerInvariant(), g.TargetLanguageCode.ToLowerInvariant(),
        g.EntryCount, g.CreationTime);

    /// <summary>
    /// DeepL answers a refused glossary creation with HTTP 456 ("quota exceeded") both when the
    /// character limit is reached and when the account has as many glossaries as it may keep.
    /// Asks DeepL which one it is and says how to fix it.
    /// </summary>
    private async Task<TranslationException> ExplainGlossaryRefusalAsync(string name, Exception ex, CancellationToken cancellationToken)
    {
        DeepLUsage? usage = null;
        IReadOnlyList<DeepLGlossary>? glossaries = null;
        try { usage = await GetUsageAsync(cancellationToken); } catch (TranslationException) { }
        try { glossaries = await ListGlossariesAsync(cancellationToken); } catch (TranslationException) { }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string message;
        if (usage is { AnyLimitReached: true })
        {
            message = $"DeepL refused to create glossary '{name}': the character limit of this billing period is reached " +
                      $"({usage.CharacterCount?.ToString("N0", inv)} of {usage.CharacterLimit?.ToString("N0", inv)} characters used). " +
                      "Wait for the next billing period or upgrade the DeepL plan (lrm usage shows the numbers).";
        }
        else
        {
            var count = glossaries?.Count;
            var ours = glossaries?.Count(g => g.Name.StartsWith(GlossaryFilePrefix, StringComparison.Ordinal));
            var characters = usage?.CharacterLimit is { } limit
                ? $" although only {usage.CharacterCount?.ToString("N0", inv)} of {limit.ToString("N0", inv)} characters are used"
                : "";
            var onAccount = count is { } n ? $" ({n} glossaries on the account, {ours} created by lrm)" : "";
            message = $"DeepL refused to create glossary '{name}' (HTTP 456, quota exceeded){characters}: the account has reached " +
                      $"its limit on the number of glossaries{onAccount}. Delete glossaries lrm no longer uses with " +
                      "'lrm glossary prune' (see 'lrm glossary list'), or delete others in your DeepL account.";
        }

        return new TranslationException(TranslationErrorCode.QuotaExceeded, message, Name, isRetryable: false, ex);
    }

    /// <summary>Names of glossaries lrm creates start with this.</summary>
    public const string GlossaryFilePrefix = "lrm-";

    private async Task<IReadOnlyList<TranslationResponse>> TranslateChunkAsync(
        IReadOnlyList<TranslationRequest> chunk,
        CancellationToken cancellationToken)
    {
        EnsureConfigured();
        var first = chunk[0];

        try
        {
            var options = BuildOptions(first);
            var sourceLanguage = NormalizeSourceLanguageCode(first.SourceLanguage);
            var targetLanguage = NormalizeLanguageCode(first.TargetLanguage)!;

            var results = await WithRetriesAsync(() => _translator!.TranslateTextAsync(
                chunk.Select(r => r.SourceText),
                sourceLanguage,
                targetLanguage,
                options,
                cancellationToken), cancellationToken);

            return results.Select(r => new TranslationResponse
            {
                TranslatedText = r.Text,
                DetectedSourceLanguage = r.DetectedSourceLanguageCode,
                Provider = Name,
                FromCache = false
            }).ToList();
        }
        catch (Exception ex) when (ex is not TranslationException)
        {
            throw MapException(ex);
        }
    }

    /// <summary>
    /// Runs one request (one rate-limiter slot per attempt). Rate limits (429) and overload (503,
    /// 529 and other retryable server errors) are retried up to <see cref="DeepLRetryPolicy.MaxRetries"/>
    /// times: Retry-After when DeepL sends it, otherwise exponential backoff with jitter.
    /// </summary>
    private async Task<T> WithRetriesAsync<T>(Func<Task<T>> send, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            await _rateLimiter!.WaitAsync(cancellationToken);
            var retryAfter = RetryAfterRecorder.Begin();
            try
            {
                return await send();
            }
            catch (DeepLException ex) when (IsTransient(ex) && attempt < _retryPolicy.MaxRetries)
            {
                await _retryPolicy.Delay(GetRetryDelay(attempt, retryAfter.Value), cancellationToken);
            }
        }
    }

    private static bool IsTransient(DeepLException ex)
        => ex is TooManyRequestsException || ex.HttpStatusCode is 429 or 503 or 529 || ex.ShouldRetry == true;

    private TimeSpan GetRetryDelay(int attempt, TimeSpan? retryAfter)
    {
        var max = _retryPolicy.MaxDelay;
        if (retryAfter is { } wait)
        {
            return wait < max ? wait : max;
        }

        var exponential = TimeSpan.FromTicks(_retryPolicy.BaseDelay.Ticks << Math.Min(attempt, 20));
        var jitter = TimeSpan.FromTicks((long)(Random.Shared.NextDouble() * _retryPolicy.BaseDelay.Ticks));
        var delay = exponential + jitter;
        return delay < max ? delay : max;
    }

    private static TextTranslateOptions BuildOptions(TranslationRequest request)
    {
        var options = new TextTranslateOptions();

        if (!string.IsNullOrWhiteSpace(request.Context))
        {
            options.Context = request.Context;
        }

        var formality = ParseFormality(request.Formality);
        if (formality.HasValue)
        {
            options.Formality = formality.Value;
        }

        if (!string.IsNullOrWhiteSpace(request.GlossaryId))
        {
            options.Glossary = request.GlossaryId;
        }

        if (request.ProtectedXml)
        {
            options.TagHandling = "xml";
            options.IgnoreTags.Add(ProtectedTagName);
            // Do not let DeepL infer document structure from our inline tags
            options.OutlineDetection = false;
        }

        return options;
    }

    /// <summary>
    /// Maps a formality setting to DeepL. "less"/"more" become the "prefer_" variants, which
    /// apply where the target language supports formality and are ignored elsewhere (e.g. Greek)
    /// instead of failing the request.
    /// </summary>
    public static Formality? ParseFormality(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return value.Trim().ToLowerInvariant().Replace('-', '_') switch
        {
            "less" or "prefer_less" or "informal" => Formality.PreferLess,
            "more" or "prefer_more" or "formal" => Formality.PreferMore,
            "default" => Formality.Default,
            _ => throw new ArgumentException(
                $"Unknown formality '{value}'. Use less, more, prefer_less, prefer_more or default.")
        };
    }

    private void EnsureConfigured()
    {
        if (_translator == null || _rateLimiter == null)
        {
            throw new TranslationException(
                TranslationErrorCode.InvalidApiKey,
                "DeepL API key is not configured.",
                Name,
                isRetryable: false);
        }
    }

    /// <summary>
    /// Translates SDK exceptions into <see cref="TranslationException"/>. Messages never contain the API key.
    /// </summary>
    private TranslationException MapException(Exception ex) => ex switch
    {
        AuthorizationException => new TranslationException(
            TranslationErrorCode.InvalidApiKey,
            "Invalid DeepL API key or authorization failed.", Name, isRetryable: false, ex),
        QuotaExceededException => new TranslationException(
            TranslationErrorCode.QuotaExceeded,
            "DeepL quota exceeded. Consider upgrading your plan.", Name, isRetryable: false, ex),
        TooManyRequestsException => new TranslationException(
            TranslationErrorCode.RateLimitExceeded,
            $"DeepL rate limit exceeded (HTTP 429), still failing after {_retryPolicy.MaxRetries} retries. " +
            "Rerun the same command later to continue.", Name, isRetryable: true, ex),
        DeepLException { HttpStatusCode: 503 or 529 } deepL => new TranslationException(
            TranslationErrorCode.RateLimitExceeded,
            $"DeepL is overloaded (HTTP {deepL.HttpStatusCode}), still failing after {_retryPolicy.MaxRetries} retries. " +
            "Rerun the same command later to continue.", Name, isRetryable: true, ex),
        HttpRequestException => new TranslationException(
            TranslationErrorCode.NetworkError,
            "Network error occurred while contacting DeepL API.", Name, isRetryable: true, ex),
        OperationCanceledException => new TranslationException(
            TranslationErrorCode.Timeout,
            "DeepL translation request timed out or was cancelled.", Name, isRetryable: true, ex),
        _ => new TranslationException(
            TranslationErrorCode.Unknown,
            $"DeepL API error: {SecretRedactor.Redact(ex.Message, _apiKey)}", Name, isRetryable: false, ex)
    };

    /// <summary>
    /// Splits a group into chunks of at most <see cref="MaxTextsPerRequest"/> texts and
    /// <see cref="MaxRequestTextBytes"/> bytes of text.
    /// </summary>
    private IEnumerable<List<(TranslationRequest request, int index)>> Chunk(List<(TranslationRequest request, int index)> items)
    {
        var current = new List<(TranslationRequest request, int index)>();
        var bytes = 0;

        foreach (var item in items)
        {
            var size = Encoding.UTF8.GetByteCount(item.request.SourceText);
            if (current.Count > 0 && (current.Count >= MaxTextsPerRequest || bytes + size > MaxRequestTextBytes))
            {
                yield return current;
                current = new List<(TranslationRequest request, int index)>();
                bytes = 0;
            }

            current.Add(item);
            bytes += size;
        }

        if (current.Count > 0)
        {
            yield return current;
        }
    }

    private readonly record struct BatchKey(
        string? Source, string Target, string? Context, string? Formality, string? Glossary, bool ProtectedXml)
    {
        public static BatchKey From(TranslationRequest r) => new(
            NormalizeSourceLanguageCode(r.SourceLanguage),
            NormalizeLanguageCode(r.TargetLanguage) ?? r.TargetLanguage,
            string.IsNullOrWhiteSpace(r.Context) ? null : r.Context,
            string.IsNullOrWhiteSpace(r.Formality) ? null : r.Formality.ToLowerInvariant(),
            string.IsNullOrWhiteSpace(r.GlossaryId) ? null : r.GlossaryId,
            r.ProtectedXml);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>?> GetSupportedSourceLanguagesAsync(
        CancellationToken cancellationToken = default)
    {
        if (_translator == null)
        {
            return null;
        }

        try
        {
            var languages = await _translator.GetSourceLanguagesAsync(cancellationToken);
            return languages.Select(l => l.Code).ToList();
        }
        catch
        {
            // If fetching languages fails, return null (unknown)
            return null;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>?> GetSupportedTargetLanguagesAsync(
        CancellationToken cancellationToken = default)
    {
        if (_translator == null)
        {
            return null;
        }

        try
        {
            var languages = await _translator.GetTargetLanguagesAsync(cancellationToken);
            return languages.Select(l => l.Code).ToList();
        }
        catch
        {
            // If fetching languages fails, return null (unknown)
            return null;
        }
    }

    /// <summary>
    /// Source languages are always plain base codes for DeepL (e.g. "EN", never "EN-US").
    /// </summary>
    internal static string? NormalizeSourceLanguageCode(string? languageCode)
    {
        var normalized = NormalizeLanguageCode(languageCode);
        if (normalized == null)
        {
            return null;
        }

        var dash = normalized.IndexOf('-');
        return dash > 0 ? normalized[..dash] : normalized;
    }

    private static string NormalizeGlossaryLanguage(string languageCode)
        => NormalizeSourceLanguageCode(languageCode)!.ToLowerInvariant();

    /// <summary>
    /// Normalizes language codes for DeepL API.
    /// DeepL expects uppercase 2-letter ISO 639-1 codes (e.g., "EL", "FR").
    /// For regional variants, it uses hyphens (e.g., "EN-US", "PT-BR").
    /// </summary>
    /// <param name="languageCode">Language code in any format (e.g., "el_GR", "en-US", "fr").</param>
    /// <returns>Normalized language code for DeepL API, or null for auto-detection.</returns>
    internal static string? NormalizeLanguageCode(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return null; // Auto-detect
        }

        // Replace underscores with hyphens (e.g., "el_GR" → "el-GR")
        languageCode = languageCode.Replace('_', '-');

        // DeepL supports these regional variants with hyphens
        var supportedRegionalVariants = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "EN-US", "EN-GB",
            "PT-BR", "PT-PT",
            "ES-ES", "ES-MX",
            "ES-419", "ZH-HANS", "ZH-HANT"
        };

        // Check if it's a supported regional variant
        if (supportedRegionalVariants.Contains(languageCode))
        {
            return languageCode.ToUpperInvariant();
        }

        // For all other cases, take only the base language code (first 2 chars)
        // and convert to uppercase (e.g., "el-GR" → "EL", "fr" → "FR")
        var baseCode = languageCode.Length >= 2
            ? languageCode.Substring(0, 2).ToUpperInvariant()
            : languageCode.ToUpperInvariant();

        return baseCode;
    }
}

/// <summary>
/// DeepL account usage for the current billing period.
/// </summary>
/// <param name="CharacterCount">Characters translated so far (null if not reported).</param>
/// <param name="CharacterLimit">Character limit (null if not reported).</param>
/// <param name="AnyLimitReached">True if any limit is reached.</param>
public record DeepLUsage(long? CharacterCount, long? CharacterLimit, bool AnyLimitReached);

/// <summary>A glossary on the DeepL account.</summary>
/// <param name="Id">DeepL glossary id.</param>
/// <param name="Name">Glossary name (lrm's start with "lrm-").</param>
/// <param name="SourceLanguage">Source language (lowercase, e.g. "en").</param>
/// <param name="TargetLanguage">Target language (lowercase, e.g. "sv").</param>
/// <param name="EntryCount">Number of terms.</param>
/// <param name="CreatedAt">When it was created, if known.</param>
public record DeepLGlossary(string Id, string Name, string SourceLanguage, string TargetLanguage, int EntryCount, DateTime? CreatedAt);
