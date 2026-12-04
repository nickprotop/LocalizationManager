// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// CLDR cardinal plural categories per language (CLDR 44), as used by Android quantity strings,
/// iOS stringsdict and i18next.
/// </summary>
public static class PluralRules
{
    /// <summary>CLDR order of categories.</summary>
    public static readonly string[] CategoryOrder = { "zero", "one", "two", "few", "many", "other" };

    private static readonly string[] Other = { "other" };
    private static readonly string[] OneOther = { "one", "other" };
    private static readonly string[] OneManyOther = { "one", "many", "other" };
    private static readonly string[] OneFewOther = { "one", "few", "other" };
    private static readonly string[] OneFewManyOther = { "one", "few", "many", "other" };

    private static readonly Dictionary<string, string[]> Categories = Build();

    /// <summary>Languages whose "one" category also covers 0 (e.g. French: 0 and 1 use "one").</summary>
    private static readonly HashSet<string> OneIncludesZero = new(StringComparer.OrdinalIgnoreCase)
    {
        "fr", "pt", "hi", "bn", "fa", "am", "zu", "kn", "gu", "as", "hy", "pa", "si", "ak", "ln", "ti", "mg"
    };

    private static Dictionary<string, string[]> Build()
    {
        var map = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase);
        void Add(string[] categories, params string[] languages)
        {
            foreach (var language in languages)
            {
                map[language] = categories;
            }
        }

        Add(Other, "ja", "zh", "ko", "th", "vi", "id", "ms", "my", "lo", "km", "yo", "ig", "jv", "su", "bo", "dz", "yue", "to", "wo");
        Add(OneOther, "en", "de", "nl", "sv", "da", "nb", "no", "nn", "fi", "et", "el", "hu", "tr", "bg", "ka", "hy",
            "af", "sq", "eu", "gl", "ur", "hi", "bn", "fa", "gu", "mr", "ta", "te", "kn", "ml", "sw", "zu", "az", "kk",
            "uz", "mn", "ne", "pa", "si", "am", "is", "ky", "tk", "as", "or", "ps", "so", "ha", "ckb", "fy", "lb",
            "rm", "ug", "xh", "mk", "fil", "tl", "ak", "ln", "ti", "mg", "ky", "eo", "fo");
        Add(OneManyOther, "es", "fr", "it", "pt", "ca", "vec", "scn");
        Add(OneFewOther, "ro", "mo", "hr", "bs", "sr", "sh");
        Add(OneFewManyOther, "ru", "uk", "be", "pl", "lt", "cs", "sk");
        Add(new[] { "one", "two", "few", "other" }, "sl", "gd");
        Add(new[] { "zero", "one", "other" }, "lv");
        Add(new[] { "one", "two", "other" }, "he", "iw");
        Add(new[] { "one", "two", "few", "many", "other" }, "ga", "mt", "br");
        Add(new[] { "zero", "one", "two", "few", "many", "other" }, "ar", "cy");
        return map;
    }

    /// <summary>
    /// Plural categories a language uses, or null if the language is unknown.
    /// Accepts codes such as "fr", "pt-BR", "zh-rCN", "sr_Latn".
    /// </summary>
    public static IReadOnlyList<string>? GetCategories(string? languageCode)
    {
        if (string.IsNullOrWhiteSpace(languageCode))
        {
            return null;
        }

        var baseCode = BaseCode(languageCode);
        return Categories.TryGetValue(baseCode, out var categories) ? categories : null;
    }

    /// <summary>
    /// True when the language's "one" category is also used for 0 (fr, pt-BR, hi, …).
    /// European Portuguese (pt-PT) uses "one" only for 1.
    /// </summary>
    public static bool OneCoversZero(string languageCode)
    {
        var normalized = languageCode.Replace('_', '-').Replace("-r", "-");
        if (normalized.Equals("pt-PT", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return OneIncludesZero.Contains(BaseCode(languageCode));
    }

    private static string BaseCode(string code)
    {
        var separator = code.IndexOfAny(new[] { '-', '_' });
        return separator > 0 ? code[..separator] : code;
    }
}
