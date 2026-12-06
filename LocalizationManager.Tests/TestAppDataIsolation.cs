// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.IO;
using System.Runtime.CompilerServices;
using LocalizationManager.Core.Configuration;

namespace LocalizationManager.Tests;

/// <summary>
/// Points the application data directory (encrypted credential store, translation cache) at a
/// per-run temporary folder before any test runs, so the suite never reads or modifies the
/// developer's real API keys or cache.
/// </summary>
internal static class TestAppDataIsolation
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        AppDataPaths.OverrideDirectory = Path.Combine(
            Path.GetTempPath(), "lrm-tests-appdata-" + Guid.NewGuid().ToString("N"), "LocalizationManager");
    }
}
