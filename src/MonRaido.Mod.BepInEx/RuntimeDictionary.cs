using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MonRaido.Mod.BepInEx;

/// <summary>
/// Thread-safe, zero-dependency runtime dictionary compatible with XUnity.AutoTranslator
/// "source=target" UTF-8 files exported by MonRaido.Cli.
/// </summary>
public sealed class RuntimeDictionary
{
    private Dictionary<string, string> _exact = new(StringComparer.Ordinal);
    private Dictionary<string, string> _reverse = new(StringComparer.Ordinal);
    private readonly HashSet<string> _missingSeen = new(StringComparer.Ordinal);
    private readonly HashSet<string> _appliedTargets = new(StringComparer.Ordinal);
    private readonly object _sync = new();
    private DateTime _lastLoadedWriteUtc = DateTime.MinValue;
    private string _dictionaryPath = string.Empty;

    public int Count
    {
        get
        {
            lock (_sync)
            {
                return _exact.Count;
            }
        }
    }

    public bool TryTranslate(string? source, out string translated)
    {
        translated = string.Empty;
        if (string.IsNullOrEmpty(source))
        {
            return false;
        }

        lock (_sync)
        {
            // Prevent re-translating or collecting text we already replaced.
            if (_appliedTargets.Contains(source!))
            {
                return false;
            }

            if (_exact.TryGetValue(source!, out var hit))
            {
                translated = hit;
                return true;
            }

            var trimmed = source!.Trim();
            if (trimmed.Length > 0 && _exact.TryGetValue(trimmed, out var trimmedHit))
            {
                var leading = source.Length - source.TrimStart().Length;
                var trailing = source.Length - source.TrimEnd().Length;
                translated = source.Substring(0, leading) + trimmedHit + source.Substring(source.Length - trailing);
                return true;
            }
        }

        return false;
    }

    public bool IsKnownTranslatedOutput(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return false;
        }

        lock (_sync)
        {
            return _appliedTargets.Contains(value!) || _appliedTargets.Contains(value!.Trim());
        }
    }

    public bool TryGetOriginal(string? translated, out string original)
    {
        original = string.Empty;
        if (string.IsNullOrEmpty(translated))
        {
            return false;
        }

        lock (_sync)
        {
            if (_reverse.TryGetValue(translated!, out var hit))
            {
                original = hit;
                return true;
            }

            var trimmed = translated!.Trim();
            if (trimmed.Length > 0 && _reverse.TryGetValue(trimmed, out var trimmedHit))
            {
                var leading = translated.Length - translated.TrimStart().Length;
                var trailing = translated.Length - translated.TrimEnd().Length;
                original = translated.Substring(0, leading) + trimmedHit + translated.Substring(translated.Length - trailing);
                return true;
            }
        }

        return false;
    }

    public int LoadFromAutoTranslatorTxt(string filePath)
    {
        _dictionaryPath = filePath;
        if (!File.Exists(filePath))
        {
            return 0;
        }

        var updated = new Dictionary<string, string>(StringComparer.Ordinal);
        var updatedReverse = new Dictionary<string, string>(StringComparer.Ordinal);
        var targets = new HashSet<string>(StringComparer.Ordinal);

        foreach (var rawLine in File.ReadAllLines(filePath, Encoding.UTF8))
        {
            var line = rawLine.TrimEnd('\r', '\n');
            if (line.Length == 0 ||
                line.StartsWith("//", StringComparison.Ordinal) ||
                line.StartsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            var splitIndex = FindUnescapedEquals(line);
            if (splitIndex <= 0)
            {
                continue;
            }

            var key = UnescapeAutoTranslator(line.Substring(0, splitIndex));
            var value = UnescapeAutoTranslator(line.Substring(splitIndex + 1));
            if (key.Length > 0 && value.Length > 0)
            {
                updated[key] = value;
                if (!updatedReverse.ContainsKey(value))
                {
                    updatedReverse[value] = key;
                }
                targets.Add(value);
            }
        }

        lock (_sync)
        {
            _exact = updated;
            _reverse = updatedReverse;
            _appliedTargets.Clear();
            foreach (var target in targets)
            {
                _appliedTargets.Add(target);
            }

            _lastLoadedWriteUtc = File.GetLastWriteTimeUtc(filePath);
            return _exact.Count;
        }
    }

    public bool ReloadIfChanged()
    {
        if (string.IsNullOrEmpty(_dictionaryPath) || !File.Exists(_dictionaryPath))
        {
            return false;
        }

        var writeUtc = File.GetLastWriteTimeUtc(_dictionaryPath);
        if (writeUtc <= _lastLoadedWriteUtc)
        {
            return false;
        }

        LoadFromAutoTranslatorTxt(_dictionaryPath);
        return true;
    }

    public bool AddAndPersist(string source, string translated)
    {
        if (string.IsNullOrWhiteSpace(source) || string.IsNullOrWhiteSpace(translated))
        {
            return false;
        }

        var trimmedSource = source.Trim();
        var trimmedTarget = translated.Trim();

        lock (_sync)
        {
            _exact[trimmedSource] = trimmedTarget;
            if (!_reverse.ContainsKey(trimmedTarget))
            {
                _reverse[trimmedTarget] = trimmedSource;
            }
            _appliedTargets.Add(trimmedTarget);

            if (!string.IsNullOrEmpty(_dictionaryPath))
            {
                var directory = Path.GetDirectoryName(_dictionaryPath);
                if (!string.IsNullOrEmpty(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                var line = EscapeAutoTranslator(trimmedSource) + "=" + EscapeAutoTranslator(trimmedTarget) + Environment.NewLine;
                File.AppendAllText(_dictionaryPath, line, new UTF8Encoding(false));
                _lastLoadedWriteUtc = File.GetLastWriteTimeUtc(_dictionaryPath);
            }
        }

        return true;
    }

    public bool RecordMissing(string missingFilePath, string source, int minLength = 2)
    {
        if (!RuntimeTextFilter.ShouldCollect(source, minLength))
        {
            return false;
        }

        lock (_sync)
        {
            if (_exact.ContainsKey(source) || _exact.ContainsKey(source.Trim()))
            {
                return false;
            }

            if (_appliedTargets.Contains(source) || _appliedTargets.Contains(source.Trim()))
            {
                return false;
            }

            var normalized = EscapeAutoTranslator(source.Trim());
            if (!_missingSeen.Add(normalized))
            {
                return false;
            }

            var directory = Path.GetDirectoryName(missingFilePath);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            File.AppendAllText(missingFilePath, normalized + Environment.NewLine, new UTF8Encoding(false));
            return true;
        }
    }

    public static string EscapeAutoTranslator(string value) =>
        value
            .Replace("\\", "\\\\")
            .Replace("\r\n", "\\n")
            .Replace("\n", "\\n")
            .Replace("\r", "\\n")
            .Replace("=", "\\=");

    public static string UnescapeAutoTranslator(string value)
    {
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var ch = value[i];
            if (ch == '\\' && i + 1 < value.Length)
            {
                var next = value[i + 1];
                switch (next)
                {
                    case 'n':
                        sb.Append('\n');
                        i++;
                        continue;
                    case 'r':
                        sb.Append('\r');
                        i++;
                        continue;
                    case '=':
                        sb.Append('=');
                        i++;
                        continue;
                    case '\\':
                        sb.Append('\\');
                        i++;
                        continue;
                }
            }

            sb.Append(ch);
        }

        return sb.ToString();
    }

    private static int FindUnescapedEquals(string line)
    {
        var backslashes = 0;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '\\')
            {
                backslashes++;
                continue;
            }

            if (line[i] == '=' && backslashes % 2 == 0)
            {
                return i;
            }

            backslashes = 0;
        }

        return -1;
    }
}
