// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Text.RegularExpressions;

namespace LocalizationManager.Core.Translation;

/// <summary>
/// Removes API keys from text that may end up in logs or error output.
/// </summary>
public static partial class SecretRedactor
{
    private const string Mask = "***";

    /// <summary>
    /// Replaces every occurrence of <paramref name="secret"/> and anything shaped like a DeepL key
    /// (GUID, optionally followed by ":fx") with "***".
    /// </summary>
    public static string Redact(string? text, string? secret = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text ?? string.Empty;
        }

        if (!string.IsNullOrEmpty(secret))
        {
            text = text.Replace(secret, Mask, StringComparison.Ordinal);
        }

        return DeepLKeyPattern().Replace(text, Mask);
    }

    [GeneratedRegex(@"\b[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}(:fx)?\b")]
    private static partial Regex DeepLKeyPattern();
}
