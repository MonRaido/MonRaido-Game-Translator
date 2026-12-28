using System.Text;
using System.Xml.Linq;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Unity.FileMode;

/// <summary>
/// Extracts and patches Unity/game XML string tables formatted as
/// &lt;resource&gt;&lt;string name="Key"&gt;Value&lt;/string&gt;&lt;/resource&gt;
/// (or Android/Unity &lt;resources&gt; variants).
/// </summary>
public sealed class XmlResourceExtractor : ITextExtractor
{
    public bool CanHandle(string filePath) =>
        Path.GetExtension(filePath).Equals(".xml", StringComparison.OrdinalIgnoreCase);

    public bool IsSupportedResourceXml(string filePath)
    {
        try
        {
            var doc = LoadXmlLenient(filePath);
            var root = doc.Root;
            if (root is null)
            {
                return false;
            }

            if (root.Name.LocalName.Equals("resource", StringComparison.OrdinalIgnoreCase) ||
                root.Name.LocalName.Equals("resources", StringComparison.OrdinalIgnoreCase))
            {
                return root.Elements("string").Any(el => el.Attribute("name") is not null);
            }

            return false;
        }
        catch
        {
            return false;
        }
    }

    public IReadOnlyList<TranslationEntry> Extract(string gameDirectory, string filePath)
    {
        if (!IsSupportedResourceXml(filePath))
        {
            return [];
        }

        var doc = LoadXmlLenient(filePath);
        var root = doc.Root!;
        var relativePath = Path.GetRelativePath(gameDirectory, filePath).Replace('\\', '/');
        var entries = new List<TranslationEntry>();
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var element in root.Elements("string"))
        {
            var key = element.Attribute("name")?.Value?.Trim();
            if (string.IsNullOrEmpty(key) || !seenKeys.Add(key))
            {
                continue;
            }

            var value = element.Value;
            if (string.IsNullOrWhiteSpace(value))
            {
                continue;
            }

            entries.Add(new TranslationEntry
            {
                Id = TextHasher.CreateEntryId(relativePath, key),
                Key = key,
                SourceFile = relativePath,
                SourceText = value,
                SourceHash = TextHasher.ComputeSha256Hex(value),
                Context = "xml-string",
                Status = TranslationStatus.Untranslated
            });
        }

        return entries;
    }

    public int ApplyTranslations(string filePath, IReadOnlyDictionary<string, string> translationsByKey)
    {
        if (!IsSupportedResourceXml(filePath))
        {
            return 0;
        }

        var doc = LoadXmlLenient(filePath);
        var root = doc.Root!;
        var applied = 0;

        foreach (var element in root.Elements("string"))
        {
            var key = element.Attribute("name")?.Value?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            if (translationsByKey.TryGetValue(key, out var translated))
            {
                element.Value = translated;
                applied++;
            }
        }

        if (applied > 0)
        {
            SaveXmlUtf8(doc, filePath);
        }

        return applied;
    }

    /// <summary>
    /// Reads key -> value pairs from an existing target-language resource XML file
    /// (e.g. language_data_turkish.xml) to seed partial translations without re-translating.
    /// </summary>
    public static Dictionary<string, string> ReadKeyValueMap(string filePath)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var doc = LoadXmlLenient(filePath);
        var root = doc.Root;
        if (root is null)
        {
            return map;
        }

        foreach (var element in root.Elements("string"))
        {
            var key = element.Attribute("name")?.Value?.Trim();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            var value = element.Value;
            if (!string.IsNullOrWhiteSpace(value))
            {
                map[key] = value;
            }
        }

        return map;
    }

    /// <summary>
    /// Writes a new target-language XML resource file containing every translated key
    /// in the same &lt;resource&gt;&lt;string name="..."&gt;...&lt;/string&gt;&lt;/resource&gt; layout.
    /// </summary>
    public static int WriteLanguageFile(string outputPath, IEnumerable<TranslationEntry> entries, bool includeApprovedAndMachine = true)
    {
        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var root = new XElement("resource");
        var count = 0;
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Key) ||
                string.IsNullOrWhiteSpace(entry.TranslatedText) ||
                entry.Status == TranslationStatus.Ignored)
            {
                continue;
            }

            if (!includeApprovedAndMachine && entry.Status != TranslationStatus.Approved)
            {
                continue;
            }

            if (!seen.Add(entry.Key))
            {
                continue;
            }

            root.Add(new XElement("string", new XAttribute("name", entry.Key), entry.TranslatedText));
            count++;
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        SaveXmlUtf8(doc, fullPath);
        return count;
    }

    private static XDocument LoadXmlLenient(string filePath)
    {
        var raw = File.ReadAllText(filePath, Encoding.UTF8);
        return XDocument.Parse(raw, LoadOptions.PreserveWhitespace);
    }

    private static void SaveXmlUtf8(XDocument doc, string filePath)
    {
        using var writer = new Utf8StringWriter();
        doc.Save(writer, SaveOptions.None);
        File.WriteAllText(filePath, writer.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    private sealed class Utf8StringWriter : StringWriter
    {
        public override Encoding Encoding => new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
    }
}
