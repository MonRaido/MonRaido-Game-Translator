using System.Text;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Unity.FileMode;

/// <summary>
/// RFC-4180 aware CSV extractor that keeps row/column indexes stable and skips
/// obvious identifier columns.
/// </summary>
public sealed class CsvTextExtractor : ITextExtractor
{
    private static readonly HashSet<string> NonTextHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "key", "id", "guid", "uuid", "hash", "tag", "speaker_id", "voice", "audio", "sprite", "icon"
    };

    public bool CanHandle(string filePath) =>
        Path.GetExtension(filePath).Equals(".csv", StringComparison.OrdinalIgnoreCase);

    public IReadOnlyList<TranslationEntry> Extract(string gameDirectory, string filePath)
    {
        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var (rows, _) = ParseCsv(content);
        if (rows.Count <= 1)
        {
            return [];
        }

        var relativePath = Path.GetRelativePath(gameDirectory, filePath).Replace('\\', '/');
        var headers = rows[0];
        var entries = new List<TranslationEntry>();

        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var header = c < headers.Count ? headers[c].Trim() : $"col{c}";
                if (c == 0 && (NonTextHeaders.Contains(header) || header.Equals("key", StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                if (NonTextHeaders.Contains(header))
                {
                    continue;
                }

                var value = row[c];
                if (string.IsNullOrWhiteSpace(value) || !value.Any(char.IsLetter))
                {
                    continue;
                }

                var rowKey = row.Count > 0 && !string.IsNullOrWhiteSpace(row[0]) ? row[0].Trim() : $"r{r}";
                var key = $"row[{r}].col[{c}] ({header})";
                entries.Add(new TranslationEntry
                {
                    Id = TextHasher.CreateEntryId(relativePath, key),
                    Key = key,
                    SourceFile = relativePath,
                    SourceText = value,
                    SourceHash = TextHasher.ComputeSha256Hex(value),
                    Context = $"{rowKey} | {header}",
                    Status = TranslationStatus.Untranslated
                });
            }
        }

        return entries;
    }

    public int ApplyTranslations(string filePath, IReadOnlyDictionary<string, string> translationsByKey)
    {
        var content = File.ReadAllText(filePath, Encoding.UTF8);
        var (rows, lineEnding) = ParseCsv(content);
        if (rows.Count <= 1)
        {
            return 0;
        }

        var headers = rows[0];
        var applied = 0;

        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                var header = c < headers.Count ? headers[c].Trim() : $"col{c}";
                var key = $"row[{r}].col[{c}] ({header})";
                if (translationsByKey.TryGetValue(key, out var translated))
                {
                    row[c] = translated;
                    applied++;
                }
            }
        }

        if (applied > 0)
        {
            var output = SerializeCsv(rows, lineEnding);
            File.WriteAllText(filePath, output, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        return applied;
    }

    public static (List<List<string>> Rows, string LineEnding) ParseCsv(string content)
    {
        var lineEnding = content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        var rows = new List<List<string>>();
        var currentRow = new List<string>();
        var currentField = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];

            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        currentField.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    currentField.Append(ch);
                }

                continue;
            }

            if (ch == '"')
            {
                inQuotes = true;
            }
            else if (ch == ',')
            {
                currentRow.Add(currentField.ToString());
                currentField.Clear();
            }
            else if (ch == '\r')
            {
                if (i + 1 < content.Length && content[i + 1] == '\n')
                {
                    i++;
                }

                currentRow.Add(currentField.ToString());
                currentField.Clear();
                rows.Add(currentRow);
                currentRow = [];
            }
            else if (ch == '\n')
            {
                currentRow.Add(currentField.ToString());
                currentField.Clear();
                rows.Add(currentRow);
                currentRow = [];
            }
            else
            {
                currentField.Append(ch);
            }
        }

        if (currentField.Length > 0 || currentRow.Count > 0)
        {
            currentRow.Add(currentField.ToString());
            rows.Add(currentRow);
        }

        return (rows, lineEnding);
    }

    public static string SerializeCsv(IReadOnlyList<IReadOnlyList<string>> rows, string lineEnding = "\r\n")
    {
        var sb = new StringBuilder();
        for (var r = 0; r < rows.Count; r++)
        {
            var row = rows[r];
            for (var c = 0; c < row.Count; c++)
            {
                if (c > 0)
                {
                    sb.Append(',');
                }

                var field = row[c];
                var needsQuotes = field.IndexOfAny([',', '"', '\r', '\n']) >= 0;
                if (needsQuotes)
                {
                    sb.Append('"').Append(field.Replace("\"", "\"\"", StringComparison.Ordinal)).Append('"');
                }
                else
                {
                    sb.Append(field);
                }
            }

            if (r < rows.Count - 1)
            {
                sb.Append(lineEnding);
            }
        }

        return sb.ToString();
    }
}
