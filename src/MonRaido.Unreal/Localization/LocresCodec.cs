using System.Text;

namespace MonRaido.Unreal.Localization;

public enum LocresVersion : byte
{
    Legacy = 0,
    Compact = 1,
    Optimized = 2,
    OptimizedCityHash64 = 3
}

public sealed class LocresEntry
{
    public string Key { get; set; } = string.Empty;
    public uint KeyHash { get; set; }
    public uint SourceStringHash { get; set; }
    public string Value { get; set; } = string.Empty;
}

public sealed class LocresNamespace
{
    public string Name { get; set; } = string.Empty;
    public uint NameHash { get; set; }
    public List<LocresEntry> Entries { get; set; } = [];
}

public sealed class LocresFile
{
    public LocresVersion Version { get; set; } = LocresVersion.OptimizedCityHash64;
    public List<LocresNamespace> Namespaces { get; set; } = [];

    public int TotalEntries => Namespaces.Sum(n => n.Entries.Count);
}

/// <summary>
/// Pure C# reader &amp; lossless writer for Unreal Engine binary .locres files
/// (v0 Legacy, v1 Compact, v2 Optimized, v3 OptimizedCityHash64).
/// Preserves exact namespace/key/source hashes so UE4/UE5 O(1) lookups remain valid.
/// </summary>
public static class LocresCodec
{
    private static readonly byte[] MagicBytes =
    [
        0x0E, 0x14, 0x74, 0x75, 0x67, 0x4A, 0x03, 0xFC,
        0x4A, 0x15, 0x90, 0x9D, 0xC3, 0x37, 0x7F, 0x1B
    ];

    public static LocresFile Read(byte[] data)
    {
        using var ms = new MemoryStream(data, writable: false);
        using var reader = new BinaryReader(ms, Encoding.UTF8, leaveOpen: false);

        var file = new LocresFile();
        if (data.Length >= 17 && MatchesMagic(data))
        {
            ms.Seek(16, SeekOrigin.Begin);
            file.Version = (LocresVersion)reader.ReadByte();
        }
        else
        {
            file.Version = LocresVersion.Legacy;
        }

        if (file.Version == LocresVersion.Legacy)
        {
            ReadLegacy(reader, file);
            return file;
        }

        var localizedStringsOffset = reader.ReadInt64();
        var currentPos = ms.Position;

        ms.Seek(localizedStringsOffset, SeekOrigin.Begin);
        var localizedCount = reader.ReadInt32();
        var localizedStrings = new string[localizedCount];
        for (var i = 0; i < localizedCount; i++)
        {
            localizedStrings[i] = ReadFString(reader);
            if (file.Version >= LocresVersion.Optimized)
            {
                _ = reader.ReadInt32(); // refCount
            }
        }

        ms.Seek(currentPos, SeekOrigin.Begin);
        if (file.Version >= LocresVersion.Optimized)
        {
            _ = reader.ReadUInt32(); // total entries count
        }

        var namespaceCount = reader.ReadUInt32();
        for (uint n = 0; n < namespaceCount; n++)
        {
            var ns = new LocresNamespace();
            if (file.Version >= LocresVersion.Optimized)
            {
                ns.NameHash = reader.ReadUInt32();
            }

            ns.Name = ReadFString(reader);
            var keyCount = reader.ReadUInt32();
            for (uint k = 0; k < keyCount; k++)
            {
                var entry = new LocresEntry();
                if (file.Version >= LocresVersion.Optimized)
                {
                    entry.KeyHash = reader.ReadUInt32();
                }

                entry.Key = ReadFString(reader);
                entry.SourceStringHash = reader.ReadUInt32();
                var stringIndex = reader.ReadInt32();
                entry.Value = stringIndex >= 0 && stringIndex < localizedStrings.Length
                    ? localizedStrings[stringIndex]
                    : string.Empty;
                ns.Entries.Add(entry);
            }

            file.Namespaces.Add(ns);
        }

        return file;
    }

    public static byte[] Write(LocresFile file)
    {
        ArgumentNullException.ThrowIfNull(file);
        using var ms = new MemoryStream();
        using var writer = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true);

        if (file.Version == LocresVersion.Legacy)
        {
            WriteLegacy(writer, file);
            writer.Flush();
            return ms.ToArray();
        }

        writer.Write(MagicBytes);
        writer.Write((byte)file.Version);

        var offsetPlaceholderPos = ms.Position;
        writer.Write(0L); // localizedStringsOffset placeholder

        // Deduplicate localized strings and keep exact RefCounts.
        var stringToIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var uniqueStrings = new List<string>();
        var refCounts = new List<int>();
        var totalEntries = 0;

        foreach (var ns in file.Namespaces)
        {
            foreach (var entry in ns.Entries)
            {
                totalEntries++;
                var val = entry.Value ?? string.Empty;
                if (!stringToIndex.TryGetValue(val, out var idx))
                {
                    idx = uniqueStrings.Count;
                    stringToIndex[val] = idx;
                    uniqueStrings.Add(val);
                    refCounts.Add(1);
                }
                else
                {
                    refCounts[idx]++;
                }
            }
        }

        if (file.Version >= LocresVersion.Optimized)
        {
            writer.Write((uint)totalEntries);
        }

        writer.Write((uint)file.Namespaces.Count);
        foreach (var ns in file.Namespaces)
        {
            if (file.Version >= LocresVersion.Optimized)
            {
                writer.Write(ns.NameHash);
            }

            WriteFString(writer, ns.Name);
            writer.Write((uint)ns.Entries.Count);

            foreach (var entry in ns.Entries)
            {
                if (file.Version >= LocresVersion.Optimized)
                {
                    writer.Write(entry.KeyHash);
                }

                WriteFString(writer, entry.Key);
                writer.Write(entry.SourceStringHash);
                writer.Write(stringToIndex[entry.Value ?? string.Empty]);
            }
        }

        var localizedStringsOffset = ms.Position;
        writer.Write(uniqueStrings.Count);
        for (var i = 0; i < uniqueStrings.Count; i++)
        {
            WriteFString(writer, uniqueStrings[i]);
            if (file.Version >= LocresVersion.Optimized)
            {
                writer.Write(refCounts[i]);
            }
        }

        ms.Seek(offsetPlaceholderPos, SeekOrigin.Begin);
        writer.Write(localizedStringsOffset);
        writer.Flush();
        return ms.ToArray();
    }

    private static void ReadLegacy(BinaryReader reader, LocresFile file)
    {
        var nsCount = reader.ReadInt32();
        for (var n = 0; n < nsCount; n++)
        {
            var ns = new LocresNamespace { Name = ReadFString(reader) };
            var keyCount = reader.ReadInt32();
            for (var k = 0; k < keyCount; k++)
            {
                var key = ReadFString(reader);
                var sourceHash = reader.ReadUInt32();
                var localized = ReadFString(reader);
                ns.Entries.Add(new LocresEntry
                {
                    Key = key,
                    SourceStringHash = sourceHash,
                    Value = localized
                });
            }

            file.Namespaces.Add(ns);
        }
    }

    private static void WriteLegacy(BinaryWriter writer, LocresFile file)
    {
        writer.Write(file.Namespaces.Count);
        foreach (var ns in file.Namespaces)
        {
            WriteFString(writer, ns.Name);
            writer.Write(ns.Entries.Count);
            foreach (var entry in ns.Entries)
            {
                WriteFString(writer, entry.Key);
                writer.Write(entry.SourceStringHash);
                WriteFString(writer, entry.Value);
            }
        }
    }

    private static bool MatchesMagic(byte[] data)
    {
        for (var i = 0; i < MagicBytes.Length; i++)
        {
            if (data[i] != MagicBytes[i]) return false;
        }

        return true;
    }

    private static string ReadFString(BinaryReader reader)
    {
        var length = reader.ReadInt32();
        if (length == 0)
        {
            return string.Empty;
        }

        if (length < 0)
        {
            var charCount = -length;
            var bytes = reader.ReadBytes(charCount * 2);
            var text = Encoding.Unicode.GetString(bytes);
            return text.EndsWith('\0') ? text[..^1] : text;
        }
        else
        {
            var bytes = reader.ReadBytes(length);
            var text = Encoding.ASCII.GetString(bytes);
            return text.EndsWith('\0') ? text[..^1] : text;
        }
    }

    private static void WriteFString(BinaryWriter writer, string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            writer.Write(0);
            return;
        }

        var hasNonAscii = false;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] > 0x7F)
            {
                hasNonAscii = true;
                break;
            }
        }

        if (hasNonAscii)
        {
            var withNull = value + "\0";
            var bytes = Encoding.Unicode.GetBytes(withNull);
            writer.Write(-withNull.Length);
            writer.Write(bytes);
        }
        else
        {
            var withNull = value + "\0";
            var bytes = Encoding.ASCII.GetBytes(withNull);
            writer.Write(bytes.Length);
            writer.Write(bytes);
        }
    }
}
