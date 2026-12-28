using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using MonRaido.Core.Models;
using MonRaido.Core.Text;
using MonRaido.Unreal.Localization;

namespace MonRaido.Unreal.Packaging;

/// <summary>
/// Reads *.locres files directly from classic UE4/UE5 .pak archives AND modern
/// UE5 IoStore (.utoc/.ucas) containers using CUE4Parse (no external tools required).
/// </summary>
public sealed class UnrealPakReader
{
    public IReadOnlyList<string> ListLocresFiles(
        string paksDirectory,
        string? ueVersion = null,
        string? aesKeyHex = null,
        bool includeEngine = false)
    {
        using var provider = CreateAndMountProvider(paksDirectory, ueVersion, aesKeyHex);
        var query = provider.Files.Keys
            .Where(k => k.EndsWith(".locres", StringComparison.OrdinalIgnoreCase));

        if (!includeEngine)
        {
            query = query.Where(k =>
            {
                var norm = k.Replace('\\', '/').TrimStart('/');
                return !norm.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase) &&
                       norm.Contains("/Content/Localization/", StringComparison.OrdinalIgnoreCase);
            });
        }

        return query
            .OrderByDescending(k => k.Contains("/Content/Localization/Game/", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(k => k.Contains("/en/", StringComparison.OrdinalIgnoreCase) ||
                                    k.Contains("/en-US/", StringComparison.OrdinalIgnoreCase))
            .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public IReadOnlyList<string> ListUfontFiles(
        string paksDirectory,
        string? ueVersion = null,
        string? aesKeyHex = null)
    {
        using var provider = CreateAndMountProvider(paksDirectory, ueVersion, aesKeyHex);
        return provider.Files.Keys
            .Where(k => k.EndsWith(".ufont", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(k => k.Contains("/Content/Fonts/", StringComparison.OrdinalIgnoreCase) ||
                                    k.Contains("/Content/UI/Fonts/", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(k => !k.StartsWith("Engine/", StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(k => k.EndsWith("DroidSansFallback.ufont", StringComparison.OrdinalIgnoreCase))
            .ThenBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public byte[] ExtractFileBytes(string paksDirectory, string internalPath, string? ueVersion = null, string? aesKeyHex = null)
    {
        using var provider = CreateAndMountProvider(paksDirectory, ueVersion, aesKeyHex);
        if (!provider.TrySaveAsset(internalPath, out var bytes))
        {
            // Try case-insensitive fallback match.
            var match = provider.Files.Keys.FirstOrDefault(k =>
                k.Equals(internalPath, StringComparison.OrdinalIgnoreCase));
            if (match is null || !provider.TrySaveAsset(match, out bytes))
            {
                throw new FileNotFoundException($"File not found in pak/IoStore: {internalPath}");
            }
        }

        return bytes;
    }

    public IReadOnlyList<TranslationEntry> ExtractLocresEntries(
        string paksDirectory,
        string internalLocresPath,
        string? ueVersion = null,
        string? aesKeyHex = null)
    {
        var bytes = ExtractFileBytes(paksDirectory, internalLocresPath, ueVersion, aesKeyHex);
        var locres = LocresCodec.Read(bytes);
        var normalizedPath = internalLocresPath.Replace('\\', '/').TrimStart('/');
        var entries = new List<TranslationEntry>();

        foreach (var ns in locres.Namespaces)
        {
            foreach (var entry in ns.Entries)
            {
                if (string.IsNullOrWhiteSpace(entry.Value))
                {
                    continue;
                }

                var key = $"{ns.Name}::{entry.Key}";
                entries.Add(new TranslationEntry
                {
                    Id = TextHasher.CreateEntryId(normalizedPath, key),
                    Key = key,
                    SourceFile = normalizedPath,
                    SourceText = entry.Value,
                    SourceHash = TextHasher.ComputeSha256Hex(entry.Value),
                    Context = string.IsNullOrEmpty(ns.Name) ? "locres" : ns.Name,
                    Status = TranslationStatus.Untranslated
                });
            }
        }

        return entries;
    }

    public static EGame MapUeVersion(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return EGame.GAME_UE5_4;
        }

        if (version.StartsWith("5.6", StringComparison.Ordinal)) return EGame.GAME_UE5_6;
        if (version.StartsWith("5.5", StringComparison.Ordinal)) return EGame.GAME_UE5_5;
        if (version.StartsWith("5.4", StringComparison.Ordinal)) return EGame.GAME_UE5_4;
        if (version.StartsWith("5.3", StringComparison.Ordinal)) return EGame.GAME_UE5_3;
        if (version.StartsWith("5.2", StringComparison.Ordinal)) return EGame.GAME_UE5_2;
        if (version.StartsWith("5.1", StringComparison.Ordinal)) return EGame.GAME_UE5_1;
        if (version.StartsWith("5.0", StringComparison.Ordinal)) return EGame.GAME_UE5_0;
        if (version.StartsWith("4.27", StringComparison.Ordinal)) return EGame.GAME_UE4_27;
        if (version.StartsWith("4.26", StringComparison.Ordinal)) return EGame.GAME_UE4_26;
        if (version.StartsWith("4.25", StringComparison.Ordinal)) return EGame.GAME_UE4_25;
        return version.StartsWith("4.", StringComparison.Ordinal) ? EGame.GAME_UE4_27 : EGame.GAME_UE5_4;
    }

    private static DefaultFileProvider CreateAndMountProvider(string paksDirectory, string? ueVersion, string? aesKeyHex)
    {
        var fullPaks = Path.GetFullPath(paksDirectory);
        var provider = new DefaultFileProvider(
            fullPaks,
            SearchOption.AllDirectories,
            isCaseInsensitive: true,
            new VersionContainer(MapUeVersion(ueVersion)));

        provider.Initialize();

        var keyHex = string.IsNullOrWhiteSpace(aesKeyHex)
            ? "0x0000000000000000000000000000000000000000000000000000000000000000"
            : aesKeyHex.Trim();
        if (!keyHex.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            keyHex = "0x" + keyHex;
        }

        provider.SubmitKey(new FGuid(), new FAesKey(keyHex));
        provider.Mount();
        return provider;
    }
}
