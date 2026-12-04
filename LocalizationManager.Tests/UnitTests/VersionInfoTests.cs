// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System.Diagnostics;
using System.IO;
using System.Xml.Linq;
using LocalizationManager.Utils;
using Xunit;

namespace LocalizationManager.Tests.UnitTests;

public class VersionInfoTests
{
    [Fact]
    public void VersionText_ContainsCsprojVersionAndAllFormats()
    {
        var csproj = FindCsproj();
        var expected = XDocument.Load(csproj).Descendants("Version").First().Value;

        Assert.Equal(expected, VersionInfo.Version);
        var text = VersionInfo.VersionText;
        Assert.StartsWith(expected + " (formats: ", text);
        foreach (var format in new[] { "resx", "json (i18next)", "android", "ios", "po", "xliff" })
        {
            Assert.Contains(format, text);
        }
    }

    private static string FindCsproj()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "LocalizationManager.csproj")))
        {
            dir = dir.Parent;
        }
        return Path.Combine(dir!.FullName, "LocalizationManager.csproj");
    }
}
