// Copyright (c) 2025 Nikolaos Protopapas
// Licensed under the MIT License
//
// Permission is hereby granted, free of charge, to any person obtaining a copy
// of this software and associated documentation files (the "Software"), to deal
// in the Software without restriction, including without limitation the rights
// to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
// copies of the Software, and to permit persons to whom the Software is
// furnished to do so, subject to the following conditions:
//
// The above copyright notice and this permission notice shall be included in all
// copies or substantial portions of the Software.
//
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
// IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
// FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
// AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
// LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
// OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
// SOFTWARE.

using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using LocalizationManager.Core.Abstractions;
using LocalizationManager.Core.Models;

namespace LocalizationManager.Core.Backends.Resx;

/// <summary>
/// RESX implementation of resource writer.
/// Writes ResourceFile objects to .resx XML files.
/// </summary>
public class ResxResourceWriter : IResourceWriter
{
    /// <inheritdoc />
    /// <remarks>
    /// An existing file keeps its layout: unchanged entries are written byte for byte, line endings
    /// and byte-order mark are kept, and new &lt;data&gt; entries follow the style of the file's
    /// entries (one line, or &lt;value&gt; on its own line), with the same indentation. A file that
    /// does not exist yet copies the header block and entry style of
    /// <see cref="ResourceFile.LayoutTemplatePath"/> (the source file) when set; a file with no
    /// entries takes its entry style from there too. Otherwise the standard multi-line layout is used.
    /// </remarks>
    public void Write(ResourceFile file)
    {
        try
        {
            var filePath = file.Language.FilePath;
            if (string.IsNullOrEmpty(filePath))
            {
                throw new ArgumentException("FilePath is required for file-based writing", nameof(file));
            }

            var existing = LoadPreservingLayout(filePath);
            var template = existing == null || DataLayout.Detect(existing.Document.Root) == null
                ? LoadPreservingLayout(file.LayoutTemplatePath)
                : null;

            LoadedResx loaded;
            if (existing != null)
            {
                loaded = existing;
            }
            else if (template != null)
            {
                loaded = template with { Document = new XDocument(template.Document) };
                RemoveDataSection(loaded.Document.Root!);
            }
            else
            {
                WriteStandardLayout(file, CreateNewResxDocument());
                return;
            }

            var root = loaded.Document.Root ?? throw new InvalidOperationException("Invalid XML structure: missing root element");
            var layout = DataLayout.Detect(root) ?? DataLayout.Detect(template?.Document.Root) ?? DataLayout.Standard;

            WriteEntries(root, file.Entries, layout);
            SaveAtomically(filePath, path => SavePreservingLayout(loaded, path));
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Failed to write .resx file '{file.Language.FilePath}': {ex.Message}", ex);
        }
    }

    /// <summary>
    /// Writes a brand-new document in the standard multi-line, 2-space layout (issue #6).
    /// </summary>
    private void WriteStandardLayout(ResourceFile file, XDocument xdoc)
    {
        WriteEntries(xdoc.Root!, file.Entries, layout: null);
        NormalizeWhitespace(xdoc.Root!);
        SaveAtomically(file.Language.FilePath, path => SaveIndented(xdoc, path));
    }

    private void WriteEntries(XElement root, List<ResourceEntry> entries, DataLayout? layout)
    {
        // Check if there are duplicate keys in file.Entries (case-insensitive per ResX specification)
        var hasDuplicates = entries
            .GroupBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .Any(g => g.Count() > 1);

        if (hasDuplicates)
        {
            // Handle duplicates: match by occurrence order
            WriteWithDuplicates(root, entries, layout);
        }
        else
        {
            // Use optimized dictionary approach for unique keys
            WriteWithUniqueKeys(root, entries, layout);
        }
    }

    private static void SaveAtomically(string filePath, Action<string> save)
    {
        // Atomic write (temporary file + rename) to prevent file corruption
        var tempPath = filePath + $".tmp.{Guid.NewGuid()}";
        try
        {
            save(tempPath);
            File.Move(tempPath, filePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
                File.Delete(tempPath);
        }
    }

    /// <summary>A loaded .resx with the formatting details XML parsing does not keep.</summary>
    private sealed record LoadedResx(XDocument Document, string NewLine, bool ByteOrderMark, string Prolog, string Epilog);

    /// <summary>
    /// Loads a file with all whitespace kept, or returns null when it does not exist or is empty.
    /// </summary>
    private static LoadedResx? LoadPreservingLayout(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return null;
        }

        var bytes = File.ReadAllBytes(path);
        if (bytes.Length == 0)
        {
            return null;
        }

        var bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        var text = new System.Text.UTF8Encoding(false).GetString(bytes, bom ? 3 : 0, bytes.Length - (bom ? 3 : 0));
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        using var reader = XmlReader.Create(new StringReader(text), ResxResourceReader.CreateSecureXmlSettings());
        var doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);

        // Text around the root element (declaration line break, trailing newline) is not part of the tree
        var rootStart = text.IndexOf("<root", StringComparison.Ordinal);
        var declarationEnd = text.IndexOf("?>", StringComparison.Ordinal);
        var prolog = declarationEnd >= 0 && declarationEnd < rootStart
            ? text[(declarationEnd + 2)..rootStart]
            : "";
        var rootEnd = text.LastIndexOf('>');
        var epilog = rootEnd >= 0 ? text[(rootEnd + 1)..] : "";

        return new LoadedResx(
            doc,
            text.Contains("\r\n") ? "\r\n" : "\n",
            bom,
            prolog.Trim().Length == 0 ? prolog : "\n",
            epilog.Trim().Length == 0 ? epilog : "");
    }

    /// <summary>
    /// Saves without re-indenting: every whitespace node of the document is written as it is.
    /// </summary>
    private static void SavePreservingLayout(LoadedResx loaded, string path)
    {
        var doc = loaded.Document;
        var settings = new XmlWriterSettings
        {
            Indent = false,
            NewLineChars = loaded.NewLine,
            NewLineHandling = NewLineHandling.Replace,
            OmitXmlDeclaration = true
        };

        var sb = new System.Text.StringBuilder();
        if (doc.Declaration != null)
        {
            sb.Append(doc.Declaration).Append(loaded.Prolog.Replace("\r\n", "\n"));
        }

        using (var sw = new StringWriter(sb))
        using (var writer = XmlWriter.Create(sw, settings))
        {
            doc.Root!.Save(writer);
        }

        sb.Append(loaded.Epilog.Replace("\r\n", "\n"));
        var text = sb.ToString().Replace("\r\n", "\n");
        if (loaded.NewLine != "\n")
        {
            text = text.Replace("\n", loaded.NewLine);
        }

        File.WriteAllText(path, text, new System.Text.UTF8Encoding(loaded.ByteOrderMark));
    }

    /// <summary>
    /// Removes the &lt;data&gt; entries (and everything after the first one) from a template, keeping
    /// the header block: comments, schema and &lt;resheader&gt; elements before the first entry.
    /// </summary>
    private static void RemoveDataSection(XElement root)
    {
        var first = root.Elements("data").FirstOrDefault();
        if (first == null)
        {
            return;
        }

        var start = first.PreviousNode is XText { } ws && string.IsNullOrWhiteSpace(ws.Value) ? (XNode)ws : first;
        var trailing = root.LastNode is XText { } last && string.IsNullOrWhiteSpace(last.Value) ? last : null;
        for (var node = start; node != null && node != trailing;)
        {
            var next = node.NextNode;
            node.Remove();
            node = next;
        }
    }

    /// <summary>
    /// How &lt;data&gt; entries are laid out in a file.
    /// </summary>
    private sealed record DataLayout(string Indent, bool SingleLine, string ChildIndent)
    {
        /// <summary>Standard .resx layout: 2-space indent, &lt;value&gt; on its own line.</summary>
        public static readonly DataLayout Standard = new("  ", false, "    ");

        /// <summary>The layout of the last &lt;data&gt; entry, or null when there is none.</summary>
        public static DataLayout? Detect(XElement? root)
        {
            var data = root?.Elements("data").LastOrDefault();
            if (data == null)
            {
                return null;
            }

            var indent = IndentBefore(data) ?? Standard.Indent;
            var childWhitespace = data.Nodes().OfType<XText>()
                .FirstOrDefault(t => string.IsNullOrWhiteSpace(t.Value) && t.Value.Contains('\n'));
            return childWhitespace == null
                ? new DataLayout(indent, true, indent + "  ")
                : new DataLayout(indent, false, AfterLastNewLine(childWhitespace.Value));
        }

        private static string? IndentBefore(XNode node)
            => node.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value) && text.Value.Contains('\n')
                ? AfterLastNewLine(text.Value)
                : null;

        private static string AfterLastNewLine(string whitespace)
            => whitespace[(whitespace.LastIndexOf('\n') + 1)..];

        /// <summary>Formats an element in this layout (child line breaks for multi-line entries).</summary>
        public XElement Format(XElement data)
        {
            if (!SingleLine)
            {
                foreach (var child in data.Elements().ToList())
                {
                    child.AddBeforeSelf(new XText("\n" + ChildIndent));
                }
                data.Add(new XText("\n" + Indent));
            }
            return data;
        }
    }

    /// <summary>
    /// Appends a new &lt;data&gt; element after the last element of the root, on its own line.
    /// Without a layout (standard documents re-indented on save) it is simply added.
    /// </summary>
    private static void AppendData(XElement root, XElement data, DataLayout? layout)
    {
        if (layout == null)
        {
            root.Add(data);
            return;
        }

        layout.Format(data);
        var lastElement = root.Elements().LastOrDefault();
        if (lastElement != null)
        {
            lastElement.AddAfterSelf(new XText("\n" + layout.Indent), data);
        }
        else
        {
            var trailing = root.LastNode is XText t && string.IsNullOrWhiteSpace(t.Value) ? t : null;
            if (trailing != null)
            {
                trailing.AddBeforeSelf(new XText("\n" + layout.Indent), data);
            }
            else
            {
                root.Add(new XText("\n" + layout.Indent), data, new XText("\n"));
            }
        }
    }

    /// <summary>
    /// Removes a &lt;data&gt; element together with the line break in front of it.
    /// </summary>
    private static void RemoveData(XElement data)
    {
        if (data.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value))
        {
            text.Remove();
        }
        data.Remove();
    }

    /// <inheritdoc />
    public Task WriteAsync(ResourceFile file, CancellationToken ct = default)
    {
        Write(file);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task CreateLanguageFileAsync(
        string baseName,
        string cultureCode,
        string targetPath,
        ResourceFile? sourceFile = null,
        bool copyEntries = true,
        CancellationToken ct = default)
    {
        // Validate culture code
        if (!IsValidCultureCode(cultureCode, out var culture))
        {
            throw new ArgumentException($"Invalid culture code: {cultureCode}", nameof(cultureCode));
        }

        // Build target file path
        var fileName = $"{baseName}.{cultureCode}.resx";
        var filePath = Path.Combine(targetPath, fileName);

        // Check if file already exists
        if (File.Exists(filePath))
        {
            throw new InvalidOperationException($"Language file already exists: {fileName}");
        }

        // Create resource file with proper structure
        var resourceFile = new ResourceFile
        {
            Language = new LanguageInfo
            {
                BaseName = baseName,
                Code = cultureCode,
                Name = culture!.DisplayName,
                IsDefault = false,
                FilePath = filePath
            },
            Entries = new List<ResourceEntry>()
        };

        // Copy entries from source if specified
        if (copyEntries && sourceFile != null)
        {
            foreach (var entry in sourceFile.Entries)
            {
                resourceFile.Entries.Add(new ResourceEntry
                {
                    Key = entry.Key,
                    Value = entry.Value,
                    Comment = entry.Comment
                });
            }
        }

        // Write to disk
        Write(resourceFile);

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task DeleteLanguageFileAsync(LanguageInfo language, CancellationToken ct = default)
    {
        if (string.IsNullOrEmpty(language.FilePath) || !File.Exists(language.FilePath))
        {
            throw new FileNotFoundException($"Language file not found: {Path.GetFileName(language.FilePath)}");
        }

        // Prevent deletion of default language
        if (language.IsDefault)
        {
            throw new InvalidOperationException(
                "Cannot delete default language file. Default language files serve as fallback for all languages.");
        }

        File.Delete(language.FilePath);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public string SerializeToString(ResourceFile file)
    {
        var xdoc = CreateNewResxDocument();
        var root = xdoc.Root!;

        foreach (var entry in file.Entries)
        {
            root.Add(CreateDataElement(entry));
        }

        // Re-indent so new entries are multi-line (issue #6), consistent with Write().
        NormalizeWhitespace(root);

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\n",
            OmitXmlDeclaration = false
        };
        // Use a UTF-8-reporting writer so the emitted declaration keeps encoding="utf-8"
        // (a plain StringWriter would force encoding="utf-16"), matching the on-disk file.
        using var sw = new Utf8StringWriter();
        using (var writer = XmlWriter.Create(sw, settings))
        {
            xdoc.Save(writer);
        }
        return sw.ToString();
    }

    /// <summary>
    /// Writes entries when all keys are unique (optimized path).
    /// </summary>
    private void WriteWithUniqueKeys(XElement root, List<ResourceEntry> entries, DataLayout? layout)
    {
        // Build a dictionary of new entries for quick lookup (case-insensitive per ResX specification)
        var newEntries = entries.ToDictionary(e => e.Key, StringComparer.OrdinalIgnoreCase);
        var processedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        // Update existing data elements in place (preserves original order)
        foreach (var dataElement in root.Elements("data").ToList())
        {
            var key = dataElement.Attribute("name")?.Value;
            if (string.IsNullOrEmpty(key)) continue;

            if (newEntries.TryGetValue(key, out var entry) && !processedKeys.Contains(key))
            {
                // Update the first occurrence
                UpdateDataElement(dataElement, entry);
                processedKeys.Add(key);
            }
            else
            {
                // Remove entries that are no longer present or are duplicate occurrences
                RemoveData(dataElement);
            }
        }

        // Add new entries that weren't in the original file (at the end)
        foreach (var entry in entries)
        {
            if (!processedKeys.Contains(entry.Key))
            {
                AppendData(root, CreateDataElement(entry), layout);
            }
        }
    }

    /// <summary>
    /// Writes entries when there are duplicate keys (handles occurrence matching).
    /// </summary>
    private void WriteWithDuplicates(XElement root, List<ResourceEntry> entries, DataLayout? layout)
    {
        // Track which entries have been written (case-insensitive per ResX specification)
        var entryIndices = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var processedEntryIndices = new HashSet<int>();

        // Process existing data elements and match to entries by occurrence order
        var existingDataElements = root.Elements("data").ToList();
        var dataElementIndex = 0;

        foreach (var dataElement in existingDataElements)
        {
            var key = dataElement.Attribute("name")?.Value;
            if (string.IsNullOrEmpty(key))
            {
                dataElementIndex++;
                continue;
            }

            // Find the Nth occurrence of this key in entries
            var occurrenceNumber = entryIndices.ContainsKey(key) ? entryIndices[key] + 1 : 1;
            entryIndices[key] = occurrenceNumber;

            // Find the corresponding entry (case-insensitive per ResX specification)
            var matchingEntries = entries
                .Select((e, i) => (e, i))
                .Where(x => x.e.Key.Equals(key, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matchingEntries.Count >= occurrenceNumber)
            {
                // Update this occurrence
                var (entry, entryIndex) = matchingEntries[occurrenceNumber - 1];
                UpdateDataElement(dataElement, entry);
                processedEntryIndices.Add(entryIndex);
            }
            else
            {
                // This occurrence no longer exists in entries - remove it
                RemoveData(dataElement);
            }

            dataElementIndex++;
        }

        // Add new entries that weren't processed (at the end)
        for (int i = 0; i < entries.Count; i++)
        {
            if (!processedEntryIndices.Contains(i))
            {
                AppendData(root, CreateDataElement(entries[i]), layout);
            }
        }
    }

    /// <summary>
    /// Updates an existing data element with new values.
    /// </summary>
    private static void UpdateDataElement(XElement dataElement, ResourceEntry entry)
    {
        var valueElement = dataElement.Element("value");
        if (valueElement != null)
        {
            valueElement.Value = entry.Value ?? string.Empty;
        }
        else
        {
            dataElement.Add(new XElement("value", entry.Value ?? string.Empty));
        }

        // Update or add comment
        var commentElement = dataElement.Element("comment");
        if (!string.IsNullOrEmpty(entry.Comment))
        {
            if (commentElement != null)
            {
                commentElement.Value = entry.Comment;
            }
            else
            {
                var comment = new XElement("comment", entry.Comment);
                var valueElement2 = dataElement.Element("value");
                if (valueElement2?.PreviousNode is XText indent && string.IsNullOrWhiteSpace(indent.Value))
                {
                    // Multi-line entry: same line break and indentation as <value>
                    valueElement2.AddAfterSelf(new XText(indent.Value), comment);
                }
                else
                {
                    dataElement.Add(comment);
                }
            }
        }
        else if (commentElement != null)
        {
            // Remove comment if it's now empty (with its line break)
            if (commentElement.PreviousNode is XText text && string.IsNullOrWhiteSpace(text.Value))
            {
                text.Remove();
            }
            commentElement.Remove();
        }
    }

    /// <summary>
    /// Removes whitespace-only text nodes that sit between elements so the document can
    /// be cleanly re-indented on save. Without this, existing files keep their original
    /// whitespace text nodes while newly-added elements have none, producing a mix of
    /// multi-line and single-line entries (issue #6). Text content inside a leaf element
    /// (e.g. the actual value text) is left untouched.
    /// </summary>
    private static void NormalizeWhitespace(XElement element)
    {
        // Only strip inter-element whitespace from container elements (those that have
        // child elements). Leaf elements like <value> hold the real text and are left as-is.
        if (element.HasElements)
        {
            foreach (var text in element.Nodes().OfType<XText>().ToList())
            {
                if (string.IsNullOrWhiteSpace(text.Value))
                {
                    text.Remove();
                }
            }

            foreach (var child in element.Elements())
            {
                NormalizeWhitespace(child);
            }
        }
    }

    /// <summary>
    /// Saves the document with consistent 2-space indentation, preserving the
    /// declaration. Mirrors the layout produced by the standard .resx writer.
    /// </summary>
    private static void SaveIndented(XDocument xdoc, string path)
    {
        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            Encoding = new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            NewLineChars = "\n",
            OmitXmlDeclaration = false
        };

        using var writer = XmlWriter.Create(path, settings);
        xdoc.Save(writer);
    }

    /// <summary>
    /// Creates a new data element for an entry.
    /// </summary>
    private static XElement CreateDataElement(ResourceEntry entry)
    {
        var dataElement = new XElement("data",
            new XAttribute("name", entry.Key),
            new XAttribute(XNamespace.Xml + "space", "preserve"),
            new XElement("value", entry.Value ?? string.Empty));

        if (!string.IsNullOrEmpty(entry.Comment))
        {
            dataElement.Add(new XElement("comment", entry.Comment));
        }

        return dataElement;
    }

    /// <summary>
    /// Creates a new .resx XML document structure.
    /// </summary>
    private static XDocument CreateNewResxDocument()
    {
        return new XDocument(
            new XDeclaration("1.0", "utf-8", null),
            new XElement("root",
                new XElement("resheader",
                    new XAttribute("name", "resmimetype"),
                    new XElement("value", "text/microsoft-resx")),
                new XElement("resheader",
                    new XAttribute("name", "version"),
                    new XElement("value", "2.0")),
                new XElement("resheader",
                    new XAttribute("name", "reader"),
                    new XElement("value", "System.Resources.ResXResourceReader, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089")),
                new XElement("resheader",
                    new XAttribute("name", "writer"),
                    new XElement("value", "System.Resources.ResXResourceWriter, System.Windows.Forms, Version=4.0.0.0, Culture=neutral, PublicKeyToken=b77a5c561934e089"))
            )
        );
    }

    /// <summary>
    /// Validates a culture code.
    /// </summary>
    private static bool IsValidCultureCode(string code, out CultureInfo? culture)
    {
        try
        {
            culture = CultureInfo.GetCultureInfo(code);
            return true;
        }
        catch (CultureNotFoundException)
        {
            culture = null;
            return false;
        }
    }

    /// <summary>
    /// StringWriter that reports UTF-8 as its encoding so XmlWriter emits
    /// <c>encoding="utf-8"</c> in the declaration instead of the default utf-16.
    /// </summary>
    private sealed class Utf8StringWriter : StringWriter
    {
        public override System.Text.Encoding Encoding => System.Text.Encoding.UTF8;
    }
}
