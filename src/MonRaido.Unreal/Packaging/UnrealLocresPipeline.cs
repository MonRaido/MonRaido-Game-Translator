using MonRaido.Core.Models;
using MonRaido.Unreal.Localization;
using MonRaido.Unreal.Packaging;
using MonRaido.Unreal.Scanning;

namespace MonRaido.Unreal.Packaging;

public sealed record UnrealBuildPakResult(
    string OutputPakPath,
    int FilesPatched,
    int EntriesApplied,
    IReadOnlyList<string>? WrittenLocresPaths = null);

public sealed class UnrealLocresPipeline
{
    private const string LocalizationMarker = "/Content/Localization/";

    private readonly UnrealGameScanner _scanner = new();
    private readonly UnrealPakReader _reader = new();

    public static string? ExtractLocalizationTarget(string internalPath)
    {
        var norm = internalPath.Replace('\\', '/').TrimStart('/');
        var markerIdx = norm.IndexOf(LocalizationMarker, StringComparison.OrdinalIgnoreCase);
        if (markerIdx < 0)
        {
            return null;
        }

        var afterMarker = markerIdx + LocalizationMarker.Length;
        var slashAfterTarget = norm.IndexOf('/', afterMarker);
        return slashAfterTarget < 0 ? null : norm[..slashAfterTarget];
    }

    public static string? ExtractCultureFromLocresPath(string internalPath)
    {
        var norm = internalPath.Replace('\\', '/').TrimStart('/');
        var markerIdx = norm.IndexOf(LocalizationMarker, StringComparison.OrdinalIgnoreCase);
        if (markerIdx < 0)
        {
            return null;
        }

        var afterMarker = markerIdx + LocalizationMarker.Length;
        var slashAfterTarget = norm.IndexOf('/', afterMarker);
        if (slashAfterTarget < 0)
        {
            return null;
        }

        var cultureStart = slashAfterTarget + 1;
        var slashAfterCulture = norm.IndexOf('/', cultureStart);
        if (slashAfterCulture <= cultureStart)
        {
            return null;
        }

        return norm[cultureStart..slashAfterCulture];
    }

    public static string RewriteLocresCulture(string internalPath, string? targetCulture)
    {
        var norm = internalPath.Replace('\\', '/').TrimStart('/');
        if (string.IsNullOrWhiteSpace(targetCulture))
        {
            return norm;
        }

        var culture = targetCulture.Trim();
        if (culture.Contains('/') || culture.Contains('\\') || culture.Contains("..", StringComparison.Ordinal))
        {
            throw new ArgumentException($"Geçersiz dil kodu: '{targetCulture}'", nameof(targetCulture));
        }

        var markerIdx = norm.IndexOf(LocalizationMarker, StringComparison.OrdinalIgnoreCase);
        if (markerIdx < 0)
        {
            return norm;
        }

        var afterMarker = markerIdx + LocalizationMarker.Length;
        var slashAfterTarget = norm.IndexOf('/', afterMarker);
        if (slashAfterTarget < 0)
        {
            return norm;
        }

        var cultureStart = slashAfterTarget + 1;
        var slashAfterCulture = norm.IndexOf('/', cultureStart);
        if (slashAfterCulture <= cultureStart)
        {
            return norm;
        }

        return string.Concat(norm.AsSpan(0, cultureStart), culture, norm.AsSpan(slashAfterCulture));
    }

    public UnrealBuildPakResult BuildModsPak(
        TranslationProject project,
        string gameDirectory,
        string? outputPakPath = null,
        string? aesKeyHex = null,
        bool includeMachineTranslated = true,
        IReadOnlyDictionary<string, string>? fontOverrides = null,
        string? overrideCulture = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var ueInfo = _scanner.Scan(gameDirectory);
        var outPak = string.IsNullOrWhiteSpace(outputPakPath)
            ? Path.Combine(ueInfo.ModsDirectory, "zzz_MonRaido_TR_P.pak")
            : Path.GetFullPath(outputPakPath);

        var grouped = project.Entries
            .Where(e =>
                !string.IsNullOrWhiteSpace(e.TranslatedText) &&
                e.SourceFile.EndsWith(".locres", StringComparison.OrdinalIgnoreCase) &&
                (e.Status == TranslationStatus.Approved ||
                 (includeMachineTranslated && e.Status == TranslationStatus.MachineTranslated)))
            .GroupBy(e => e.SourceFile.Replace('\\', '/').TrimStart('/'), StringComparer.OrdinalIgnoreCase);

        var pakEntries = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var writtenLocres = new List<string>();
        var totalApplied = 0;

        foreach (var group in grouped)
        {
            var sourceInternalPath = group.Key;
            var origBytes = _reader.ExtractFileBytes(ueInfo.PaksDirectory, sourceInternalPath, ueInfo.BaseInfo.EngineVersion, aesKeyHex);
            var locres = LocresCodec.Read(origBytes);

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in group)
            {
                map[entry.Key] = entry.TranslatedText!;
            }

            var fileApplied = 0;
            foreach (var ns in locres.Namespaces)
            {
                foreach (var entry in ns.Entries)
                {
                    var key = $"{ns.Name}::{entry.Key}";
                    if (map.TryGetValue(key, out var translated))
                    {
                        entry.Value = translated;
                        fileApplied++;
                    }
                }
            }

            if (fileApplied > 0)
            {
                var targetInternalPath = RewriteLocresCulture(sourceInternalPath, overrideCulture);
                pakEntries[targetInternalPath] = LocresCodec.Write(locres);
                writtenLocres.Add(targetInternalPath);
                totalApplied += fileApplied;
            }
        }

        if (fontOverrides is not null)
        {
            foreach (var (targetInternalUfontPath, sourceFontFile) in fontOverrides)
            {
                if (string.IsNullOrWhiteSpace(targetInternalUfontPath) ||
                    string.IsNullOrWhiteSpace(sourceFontFile) ||
                    !File.Exists(sourceFontFile))
                {
                    continue;
                }

                var normalizedTarget = targetInternalUfontPath.Replace('\\', '/').TrimStart('/');
                pakEntries[normalizedTarget] = File.ReadAllBytes(sourceFontFile);
            }
        }

        if (pakEntries.Count == 0)
        {
            throw new InvalidOperationException("Pak içine yazılacak çevrilmiş .locres veya font dosyası bulunamadı.");
        }

        // Convert mount point-relative path if needed: CUE4Parse returns "<GameName>/Content/..."
        // With mount point "../../../", UE expects "<GameName>/Content/...".
        UnrealPakWriter.WritePak(outPak, pakEntries, mountPoint: "../../../");
        return new UnrealBuildPakResult(outPak, pakEntries.Count, totalApplied, writtenLocres);
    }
}
