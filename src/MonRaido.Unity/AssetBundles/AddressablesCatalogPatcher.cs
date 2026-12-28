using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using MonRaido.Core.Storage;

namespace MonRaido.Unity.AssetBundles;

public sealed record CatalogPatchResult(bool CatalogFound, int CrcEntriesZeroed, string? CatalogPath);

/// <summary>
/// Disables Addressables bundle CRC verification in Unity's catalog.json (m_ExtraDataString)
/// using fixed-length JSON whitespace padding so m_EntryDataString byte offsets stay untouched.
/// </summary>
public static partial class AddressablesCatalogPatcher
{
    [GeneratedRegex(@"""m_Crc""\s*:\s*(\d+)", RegexOptions.Compiled)]
    private static partial Regex CrcRegex();

    [GeneratedRegex(@"""m_BundleSize""\s*:\s*(\d+)", RegexOptions.Compiled)]
    private static partial Regex BundleSizeRegex();

    public static string? FindCatalogJsonForBundle(string bundlePath)
    {
        var dir = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(bundlePath)) ?? string.Empty);
        for (var depth = 0; depth < 4 && dir is not null; depth++, dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "catalog.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    public static CatalogPatchResult DisableAllBundleCrcs(string catalogJsonPath, string? gameDirectory = null)
    {
        var fullCatalogPath = Path.GetFullPath(catalogJsonPath);
        if (!File.Exists(fullCatalogPath))
        {
            return new CatalogPatchResult(false, 0, null);
        }

        var jsonText = File.ReadAllText(fullCatalogPath, Encoding.UTF8);
        var root = JsonNode.Parse(jsonText);
        if (root is not JsonObject obj || obj["m_ExtraDataString"] is not JsonValue extraVal)
        {
            return new CatalogPatchResult(true, 0, fullCatalogPath);
        }

        var base64 = extraVal.GetValue<string>();
        var raw = Convert.FromBase64String(base64);
        var zeroed = ZeroCrcsInExtraData(raw);

        if (zeroed > 0)
        {
            if (!string.IsNullOrWhiteSpace(gameDirectory) &&
                fullCatalogPath.StartsWith(Path.GetFullPath(gameDirectory), StringComparison.OrdinalIgnoreCase))
            {
                BackupManager.EnsureBackup(gameDirectory, fullCatalogPath);
            }

            obj["m_ExtraDataString"] = Convert.ToBase64String(raw);
            var updated = obj.ToJsonString(new JsonSerializerOptions
            {
                WriteIndented = false,
                Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
            });
            File.WriteAllText(fullCatalogPath, updated, new UTF8Encoding(false));
        }

        return new CatalogPatchResult(true, zeroed, fullCatalogPath);
    }

    /// <summary>
    /// Modifies the raw decoded bytes of m_ExtraDataString in-place, preserving exact
    /// UTF-16LE byte length for every JSON entry so m_EntryDataString offsets never shift.
    /// </summary>
    public static int ZeroCrcsInExtraData(byte[] raw)
    {
        var i = 0;
        var zeroed = 0;

        while (i < raw.Length)
        {
            var tag = raw[i++];
            if (tag != 7)
            {
                break;
            }

            if (i >= raw.Length) break;
            var assemblyLen = raw[i++];
            i += assemblyLen;

            if (i >= raw.Length) break;
            var typeLen = raw[i++];
            var typeName = i + typeLen <= raw.Length
                ? Encoding.UTF8.GetString(raw, i, typeLen)
                : string.Empty;
            i += typeLen;

            if (i + 4 > raw.Length) break;
            var jsonByteLen = BitConverter.ToInt32(raw, i);
            i += 4;
            if (jsonByteLen < 0 || i + jsonByteLen > raw.Length) break;

            if (typeName.Contains("AssetBundleRequestOptions", StringComparison.Ordinal))
            {
                var json = Encoding.Unicode.GetString(raw, i, jsonByteLen);
                var replaced = CrcRegex().Replace(json, match =>
                {
                    var digits = match.Groups[1].Value;
                    if (digits == "0")
                    {
                        return match.Value;
                    }

                    zeroed++;
                    // Keep exact character length using valid JSON whitespace after ':'.
                    var replacementCore = "\"m_Crc\":0";
                    var pad = match.Value.Length - replacementCore.Length;
                    return pad > 0
                        ? "\"m_Crc\":" + new string(' ', pad) + "0"
                        : match.Value;
                });

                if (replaced.Length == json.Length && !string.Equals(replaced, json, StringComparison.Ordinal))
                {
                    var encoded = Encoding.Unicode.GetBytes(replaced);
                    if (encoded.Length == jsonByteLen)
                    {
                        Buffer.BlockCopy(encoded, 0, raw, i, jsonByteLen);
                    }
                }
            }

            i += jsonByteLen;
        }

        return zeroed;
    }
}
