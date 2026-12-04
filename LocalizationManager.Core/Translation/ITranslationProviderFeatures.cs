// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

namespace LocalizationManager.Core.Translation;

/// <summary>
/// Optional capabilities a translation provider can advertise. Providers that do not implement
/// this interface are treated as: one text per request, no tag protection, no context.
/// </summary>
public interface ITranslationProviderFeatures
{
    /// <summary>
    /// Maximum number of texts the provider accepts in a single API request.
    /// </summary>
    int MaxTextsPerRequest { get; }

    /// <summary>
    /// Whether the provider can keep &lt;x&gt;…&lt;/x&gt; tagged segments untranslated
    /// (see <see cref="TranslationRequest.ProtectedXml"/>).
    /// </summary>
    bool SupportsProtectedXml { get; }

    /// <summary>
    /// Whether <see cref="TranslationRequest.Context"/> is sent to the provider.
    /// </summary>
    bool SupportsContext { get; }

    /// <summary>
    /// Number of API requests actually sent (each batch counts once).
    /// </summary>
    long RequestsSent { get; }
}
