using System.Security.Cryptography;
using System.Text;

namespace MonRaido.Unreal.Packaging;

/// <summary>
/// Pure C# writer for classic unencrypted UE4/UE5 .pak archives (v3, mount point "../../../").
/// Works natively in Content/Paks/~mods/zzz_MonRaido_TR_P.pak to override .locres files
/// in both classic .pak and modern UE5 IoStore games without touching original game archives.
/// </summary>
public static class UnrealPakWriter
{
    public const uint PakMagic = 0x5A6F12E1;
    public const uint PakVersion = 3;

    public static void WritePak(
        string outputPakPath,
        IReadOnlyDictionary<string, byte[]> filesByInternalPath,
        string mountPoint = "../../../")
    {
        ArgumentNullException.ThrowIfNull(filesByInternalPath);
        if (filesByInternalPath.Count == 0)
        {
            throw new InvalidOperationException("Cannot write an empty .pak archive.");
        }

        var fullOut = Path.GetFullPath(outputPakPath);
        var outDir = Path.GetDirectoryName(fullOut);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        var tempPath = fullOut + ".tmp";
        var recordMeta = new List<(string RelPath, long Offset, long Size, byte[] Sha1)>();

        try
        {
            using (var fs = File.Create(tempPath))
            using (var writer = new BinaryWriter(fs, Encoding.UTF8, leaveOpen: false))
            {
                // 1. Write each FPakEntry header + payload.
                foreach (var (rawPath, content) in filesByInternalPath.OrderBy(k => k.Key, StringComparer.Ordinal))
                {
                    var normalizedPath = rawPath.Replace('\\', '/').TrimStart('/');
                    var entryStartOffset = fs.Position;
                    var sha1 = SHA1.HashData(content);

                    // Inline FPakEntry (Offset=0 inside inline record, per UE spec)
                    writer.Write(0L);                    // Offset
                    writer.Write((long)content.Length);  // Size
                    writer.Write((long)content.Length);  // UncompressedSize
                    writer.Write(0);                     // CompressionMethod = 0 (None)
                    writer.Write(sha1);                  // 20-byte SHA1
                    writer.Write((byte)0);               // Flags = 0 (not encrypted)
                    writer.Write(0);                     // CompressionBlockSize = 0

                    writer.Write(content);
                    recordMeta.Add((normalizedPath, entryStartOffset, content.Length, sha1));
                }

                // 2. Write index (MountPoint + EntryCount + entries).
                var indexOffset = fs.Position;
                byte[] indexBytes;
                using (var idxMs = new MemoryStream())
                using (var idxWriter = new BinaryWriter(idxMs, Encoding.UTF8, leaveOpen: true))
                {
                    WriteFString(idxWriter, mountPoint);
                    idxWriter.Write(recordMeta.Count);

                    foreach (var (relPath, offset, size, sha1) in recordMeta)
                    {
                        WriteFString(idxWriter, relPath);
                        idxWriter.Write(offset);  // Offset in pak file
                        idxWriter.Write(size);    // Size
                        idxWriter.Write(size);    // UncompressedSize
                        idxWriter.Write(0);       // CompressionMethod = None
                        idxWriter.Write(sha1);    // SHA1
                        idxWriter.Write((byte)0); // Flags = 0
                        idxWriter.Write(0);       // CompressionBlockSize = 0
                    }

                    idxWriter.Flush();
                    indexBytes = idxMs.ToArray();
                }

                var indexHash = SHA1.HashData(indexBytes);
                writer.Write(indexBytes);

                // 3. Write FPakInfo footer (v3: 44 bytes = magic + version + indexOffset + indexSize + indexHash).
                writer.Write(PakMagic);
                writer.Write(PakVersion);
                writer.Write(indexOffset);
                writer.Write((long)indexBytes.Length);
                writer.Write(indexHash);
            }

            File.Move(tempPath, fullOut, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    private static void WriteFString(BinaryWriter writer, string value)
    {
        var withNull = value + "\0";
        var bytes = Encoding.ASCII.GetBytes(withNull);
        writer.Write(bytes.Length);
        writer.Write(bytes);
    }
}
