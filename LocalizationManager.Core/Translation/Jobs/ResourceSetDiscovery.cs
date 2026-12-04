// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Text.RegularExpressions;
using LocalizationManager.Core.Abstractions;
using LocalizationManager.Core.Backends.Android;
using LocalizationManager.Core.Backends.iOS;

namespace LocalizationManager.Core.Translation.Jobs;

/// <summary>
/// Finds every resource file matching name patterns in an Android res/ tree or iOS project, so one
/// run can translate several files (strings.xml, plurals.xml, onboarding.xml, …).
/// </summary>
public static class ResourceSetDiscovery
{
    /// <summary>Backends that support several files per language.</summary>
    public static bool SupportsMultipleFiles(string backendName)
        => backendName.Equals("android", StringComparison.OrdinalIgnoreCase) ||
           backendName.Equals("ios", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// For Android, returns the res/ folder for a path that is the res folder itself, a module
    /// (src/main/res) or a project root (app/src/main/res). Other paths are returned unchanged.
    /// </summary>
    public static string ResolveAndroidResPath(string path)
    {
        if (HasValuesFolder(path))
        {
            return path;
        }

        foreach (var candidate in new[] { Path.Combine(path, "res"), Path.Combine(path, "src", "main", "res"), Path.Combine(path, "app", "src", "main", "res") })
        {
            if (HasValuesFolder(candidate))
            {
                return candidate;
            }
        }

        return path;
    }

    /// <summary>
    /// Discovers resource sets for the files matching <paramref name="patterns"/>
    /// (comma-separated names or globs with * and ?; "all" or "*" for every file).
    /// Sets without a default-language file or without entries are left out.
    /// </summary>
    public static List<TranslationResourceSet> Discover(
        string backendName, string path, string patterns, string? defaultLanguageCode = null)
    {
        var isAndroid = backendName.Equals("android", StringComparison.OrdinalIgnoreCase);
        if (!SupportsMultipleFiles(backendName))
        {
            throw new NotSupportedException($"Several files per run are supported for the android and ios formats, not '{backendName}'.");
        }

        var extension = isAndroid ? ".xml" : ".strings";
        var root = isAndroid ? ResolveAndroidResPath(path) : path;
        var matchers = patterns
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Equals("all", StringComparison.OrdinalIgnoreCase) ? "*" : p)
            .Select(p => Path.HasExtension(p) || p.EndsWith('*') ? p : p + extension)
            .Select(GlobToRegex)
            .ToList();

        var fileNames = LanguageFolders(root, isAndroid)
            .SelectMany(folder => Directory.GetFiles(folder, "*" + extension))
            .Select(Path.GetFileName)
            .OfType<string>()
            .Where(name => !name.Contains(".tmp.", StringComparison.Ordinal))
            .Where(name => matchers.Any(m => m.IsMatch(name)))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        var sets = new List<TranslationResourceSet>();
        foreach (var fileName in fileNames)
        {
            IResourceBackend backend = isAndroid
                ? new AndroidResourceBackend(fileName, defaultLanguageCode)
                : new IosResourceBackend(fileName, defaultLanguageCode);

            var languages = backend.Discovery.DiscoverLanguages(root);
            var source = languages.FirstOrDefault(l => l.IsDefault);
            if (source == null || backend.Reader.Read(source).Entries.Count == 0)
            {
                continue; // e.g. colors.xml, dimens.xml, or a file that only exists in values-xx/
            }

            sets.Add(TranslationResourceSet.Create(backend, languages));
        }

        return sets;
    }

    private static IEnumerable<string> LanguageFolders(string root, bool isAndroid)
    {
        if (!Directory.Exists(root))
        {
            return Enumerable.Empty<string>();
        }

        return Directory.GetDirectories(root).Where(d =>
        {
            var name = Path.GetFileName(d);
            return isAndroid
                ? AndroidCultureMapper.IsValidResourceFolder(name)
                : name.EndsWith(".lproj", StringComparison.OrdinalIgnoreCase);
        });
    }

    private static bool HasValuesFolder(string path)
        => Directory.Exists(path) && Directory.GetDirectories(path, "values*")
            .Any(d => AndroidCultureMapper.IsValidResourceFolder(Path.GetFileName(d)));

    private static Regex GlobToRegex(string glob)
        => new("^" + Regex.Escape(glob).Replace(@"\*", ".*").Replace(@"\?", ".") + "$", RegexOptions.IgnoreCase);
}
