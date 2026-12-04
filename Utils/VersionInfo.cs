// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Linq;
using System.Reflection;
using LocalizationManager.Core.Backends;

namespace LocalizationManager.Utils;

/// <summary>
/// Version text for `lrm --version`: version plus the resource formats this build supports, so a
/// stale binary (e.g. one without Android support) is obvious.
/// </summary>
public static class VersionInfo
{
    /// <summary>Version from the assembly (the .csproj Version is the single source of truth).</summary>
    public static string Version
    {
        get
        {
            var assembly = typeof(VersionInfo).Assembly;
            var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
            if (!string.IsNullOrWhiteSpace(informational))
            {
                return informational.Split('+')[0]; // drop "+<commit>" build metadata
            }
            return assembly.GetName().Version?.ToString(3) ?? "0.0.0";
        }
    }

    /// <summary>Supported resource formats, e.g. "resx, json (i18next), android, ios, po, xliff".</summary>
    public static string Formats
        => string.Join(", ", new ResourceBackendFactory().GetAvailableBackends()
            .Select(name => name == "json" ? "json (i18next)" : name));

    /// <summary>"0.7.17 (formats: resx, json (i18next), android, ios, po, xliff)".</summary>
    public static string VersionText => $"{Version} (formats: {Formats})";
}
