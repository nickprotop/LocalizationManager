// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using System.Threading.Tasks;
using DeepL;
using LocalizationManager.Core.Translation.Providers;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// A recorded DeepL /v2/translate call.
/// </summary>
public sealed class DeepLCall
{
    public List<string> Texts { get; } = new();
    public Dictionary<string, string> Parameters { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string? Get(string name) => Parameters.TryGetValue(name, out var v) ? v : null;
}

/// <summary>
/// In-process fake of the DeepL HTTP API. Translates by applying <see cref="Translate"/> to each text.
/// </summary>
public sealed class FakeDeepLHandler : HttpMessageHandler
{
    public const string ApiKey = "00000000-1111-2222-3333-444444444444:fx";

    public ConcurrentQueue<DeepLCall> Calls { get; } = new();
    public ConcurrentQueue<string> GlossariesCreated { get; } = new();

    /// <summary>Glossaries on the fake account (v2 JSON objects), in creation order.</summary>
    public List<JsonObject> Glossaries { get; } = new();

    /// <summary>Ids of glossaries deleted through the API.</summary>
    public ConcurrentQueue<string> GlossariesDeleted { get; } = new();

    /// <summary>Creating a glossary fails with HTTP 456 once the account has this many; 0 = no limit.</summary>
    public int GlossaryLimit { get; set; }

    /// <summary>Adds a glossary to the fake account as if created earlier.</summary>
    public JsonObject AddGlossary(string name, string source, string target, string? id = null)
    {
        var glossary = new JsonObject
        {
            ["glossary_id"] = id ?? "gloss-" + name,
            ["name"] = name,
            ["ready"] = true,
            ["source_lang"] = source,
            ["target_lang"] = target,
            ["creation_time"] = "2026-01-01T00:00:00.000000Z",
            ["entry_count"] = 1
        };
        lock (Glossaries) { Glossaries.Add(glossary); }
        return glossary;
    }

    /// <summary>(text, targetLang, call) → translated text.</summary>
    public Func<string, string, DeepLCall, string> Translate { get; set; } = (text, target, _) => $"[{target}]{text}";

    /// <summary>Optional delay per request (to observe parallelism).</summary>
    public TimeSpan Delay { get; set; } = TimeSpan.Zero;

    /// <summary>Fail the Nth translate call (1-based) with a 456 quota error; 0 = never.</summary>
    public int FailOnCall { get; set; }

    /// <summary>
    /// Transient errors returned, in order, by the next translate calls before they succeed:
    /// HTTP status and optional Retry-After header value.
    /// </summary>
    public ConcurrentQueue<(int Status, string? RetryAfter)> TransientErrors { get; } = new();

    /// <summary>Delays requested by the provider's retry policy (recorded instead of waited).</summary>
    public ConcurrentQueue<TimeSpan> RetryDelays { get; } = new();

    public long CharacterCount { get; set; } = 12345;
    public long CharacterLimit { get; set; } = 500000;

    private int _inFlight;
    public int MaxConcurrent { get; private set; }
    private int _callNumber;

    public static DeepLProvider CreateProvider(FakeDeepLHandler handler, int maxTextsPerRequest = 50, int rateLimit = 6000, int maxRetries = 5)
        => new(ApiKey, rateLimit, maxTextsPerRequest, CreateOptions(handler), CreateRetryPolicy(handler, maxRetries));

    /// <summary>The production client options, with this fake as the HTTP transport.</summary>
    public static DeepLClientOptions CreateOptions(FakeDeepLHandler handler)
        => DeepLProvider.CreateClientOptions(handler, "http://fake-deepl.local");

    /// <summary>The production retry policy, recording its delays instead of waiting.</summary>
    public static DeepLRetryPolicy CreateRetryPolicy(FakeDeepLHandler handler, int maxRetries = 5) => new()
    {
        MaxRetries = maxRetries,
        Delay = (delay, _) =>
        {
            handler.RetryDelays.Enqueue(delay);
            return Task.CompletedTask;
        }
    };

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;

        if (path.EndsWith("/usage"))
        {
            return Json(new JsonObject { ["character_count"] = CharacterCount, ["character_limit"] = CharacterLimit });
        }

        if (path.EndsWith("/glossaries") && request.Method == HttpMethod.Get)
        {
            lock (Glossaries)
            {
                return Json(new JsonObject { ["glossaries"] = new JsonArray(Glossaries.Select(g => g.DeepClone()).ToArray()) });
            }
        }

        if (path.EndsWith("/glossaries") && request.Method == HttpMethod.Post)
        {
            var body = await ReadParameters(request);
            var name = body.Parameters.GetValueOrDefault("name") ?? "g";
            lock (Glossaries)
            {
                if (GlossaryLimit > 0 && Glossaries.Count >= GlossaryLimit)
                {
                    return new HttpResponseMessage((HttpStatusCode)456)
                    {
                        Content = new StringContent("{\"message\":\"Quota exceeded\"}", Encoding.UTF8, "application/json")
                    };
                }
            }
            GlossariesCreated.Enqueue($"{name}|{body.Get("source_lang")}|{body.Get("target_lang")}|{body.Get("entries")}");
            return Json(AddGlossary(name, body.Get("source_lang")!, body.Get("target_lang")!).DeepClone());
        }

        if (path.Contains("/glossaries/") && request.Method == HttpMethod.Delete)
        {
            var id = path[(path.LastIndexOf('/') + 1)..];
            lock (Glossaries)
            {
                var removed = Glossaries.RemoveAll(g => (string?)g["glossary_id"] == id);
                if (removed == 0)
                {
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
                }
            }
            GlossariesDeleted.Enqueue(id);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (!path.EndsWith("/translate"))
        {
            return new HttpResponseMessage(HttpStatusCode.NotFound);
        }

        var call = await ReadParameters(request);
        Calls.Enqueue(call);
        var number = Interlocked.Increment(ref _callNumber);

        var now = Interlocked.Increment(ref _inFlight);
        lock (this) { MaxConcurrent = Math.Max(MaxConcurrent, now); }
        try
        {
            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            if (TransientErrors.TryDequeue(out var transient))
            {
                var response = new HttpResponseMessage((HttpStatusCode)transient.Status)
                {
                    Content = new StringContent("{\"message\":\"Too many requests\"}", Encoding.UTF8, "application/json")
                };
                if (transient.RetryAfter != null)
                {
                    response.Headers.TryAddWithoutValidation("Retry-After", transient.RetryAfter);
                }
                return response;
            }

            if (FailOnCall > 0 && number == FailOnCall)
            {
                return new HttpResponseMessage((HttpStatusCode)456)
                {
                    Content = new StringContent("{\"message\":\"Quota exceeded\"}", Encoding.UTF8, "application/json")
                };
            }

            var target = (call.Get("target_lang") ?? "").ToUpperInvariant();
            var translations = new JsonArray();
            foreach (var text in call.Texts)
            {
                translations.Add(new JsonObject
                {
                    ["detected_source_language"] = "EN",
                    ["text"] = Translate(text, target, call)
                });
            }

            return Json(new JsonObject { ["translations"] = translations });
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }

    private static async Task<DeepLCall> ReadParameters(HttpRequestMessage request)
    {
        var call = new DeepLCall();
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync();
        var mediaType = request.Content?.Headers.ContentType?.MediaType ?? "";

        if (mediaType.Contains("json"))
        {
            using var doc = JsonDocument.Parse(body);
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (prop.Name == "text")
                {
                    call.Texts.AddRange(prop.Value.EnumerateArray().Select(e => e.GetString()!));
                }
                else
                {
                    call.Parameters[prop.Name] = prop.Value.ValueKind switch
                    {
                        JsonValueKind.Array => string.Join(",", prop.Value.EnumerateArray().Select(e => e.ToString())),
                        _ => prop.Value.ToString()
                    };
                }
            }
        }
        else
        {
            foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = pair.Split('=', 2);
                var key = WebUtility.UrlDecode(kv[0]);
                var value = kv.Length > 1 ? WebUtility.UrlDecode(kv[1]) : "";
                if (key == "text")
                {
                    call.Texts.Add(value);
                }
                else
                {
                    call.Parameters[key] = call.Parameters.TryGetValue(key, out var existing) ? existing + "," + value : value;
                }
            }
        }

        return call;
    }

    private static HttpResponseMessage Json(JsonNode node) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(node.ToJsonString(), Encoding.UTF8, "application/json")
    };
}
