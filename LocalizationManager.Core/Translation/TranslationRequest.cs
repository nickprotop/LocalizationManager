// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

namespace LocalizationManager.Core.Translation;

/// <summary>
/// Represents a translation request to be sent to a translation provider.
/// </summary>
public class TranslationRequest
{
    /// <summary>
    /// The text to translate.
    /// </summary>
    public required string SourceText { get; init; }

    /// <summary>
    /// The source language code (e.g., "en", "fr"). If null, the provider will attempt auto-detection.
    /// </summary>
    public string? SourceLanguage { get; init; }

    /// <summary>
    /// Optional display name for source language (e.g., "English", "French"). Used for better AI prompts.
    /// </summary>
    public string? SourceLanguageName { get; init; }

    /// <summary>
    /// The target language code (e.g., "fr", "de").
    /// </summary>
    public required string TargetLanguage { get; init; }

    /// <summary>
    /// Optional display name for target language (e.g., "French", "German"). Used for better AI prompts.
    /// </summary>
    public string? TargetLanguageName { get; init; }

    /// <summary>
    /// Optional context for the translation (e.g., resource key name, comments).
    /// </summary>
    public string? Context { get; init; }

    /// <summary>
    /// Optional formality preference: "less", "more", "prefer_less", "prefer_more" or "default".
    /// Only honoured by providers that support it (DeepL). "less"/"more" are sent as the
    /// "prefer_" variants so languages without formality support do not fail.
    /// </summary>
    public string? Formality { get; init; }

    /// <summary>
    /// Optional provider glossary id (DeepL). Requires an explicit <see cref="SourceLanguage"/>.
    /// </summary>
    public string? GlossaryId { get; init; }

    /// <summary>
    /// When true, <see cref="SourceText"/> is an XML fragment whose protected parts are wrapped in
    /// &lt;x&gt;…&lt;/x&gt; tags that must come back untouched (DeepL: tag_handling=xml, ignore_tags=x).
    /// </summary>
    public bool ProtectedXml { get; init; }
}
