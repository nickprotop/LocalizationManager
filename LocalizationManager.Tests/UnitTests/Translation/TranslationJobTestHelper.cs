// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License. See LICENSE file in the project root for full license information.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using LocalizationManager.Core.Backends.Android;
using LocalizationManager.Core.Translation.Jobs;

namespace LocalizationManager.Tests.UnitTests.Translation;

/// <summary>
/// Temporary Android res/ tree for translation job tests.
/// </summary>
public sealed class AndroidResFixture : IDisposable
{
    public string ResPath { get; }

    public AndroidResFixture()
    {
        var root = Path.Combine(Path.GetTempPath(), "lrm-job-" + Guid.NewGuid().ToString("N"));
        ResPath = Path.Combine(root, "res");
        Directory.CreateDirectory(ResPath);
    }

    public string Write(string folder, string file, string body)
    {
        var dir = Path.Combine(ResPath, folder);
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, file);
        File.WriteAllText(path, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + body, new UTF8Encoding(false));
        return path;
    }

    public string Read(string folder, string file) => File.ReadAllText(Path.Combine(ResPath, folder, file));

    public bool Exists(string folder, string file) => File.Exists(Path.Combine(ResPath, folder, file));

    /// <summary>Writes values/{file} with n strings key_0..key_{n-1}.</summary>
    public void WriteStrings(int count, string file = "strings.xml")
    {
        var sb = new StringBuilder("<resources>\n");
        for (var i = 0; i < count; i++)
        {
            sb.AppendLine($"    <string name=\"key_{i}\">Text number {i} for the sample</string>");
        }
        sb.AppendLine("</resources>");
        Write("values", file, sb.ToString());
    }

    public TranslationResourceSet Set(string file = "strings.xml")
    {
        var backend = new AndroidResourceBackend(file);
        return new TranslationResourceSet
        {
            Backend = backend,
            Name = file,
            Languages = backend.Discovery.DiscoverLanguages(ResPath),
            TargetPathResolver = code => Path.Combine(ResPath, AndroidCultureMapper.CodeToFolder(code), file)
        };
    }

    public void Dispose()
    {
        try { Directory.Delete(Path.GetDirectoryName(ResPath)!, recursive: true); } catch { }
    }
}
