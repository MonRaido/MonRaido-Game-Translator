using System.IO.Compression;
using System.Text;
using System.Text.Json;
using MonRaido.Core.Models;

namespace MonRaido.Core.Packaging;

public sealed class PatchPackageMetadata
{
    public string GameName { get; set; } = string.Empty;
    public string PatchVersion { get; set; } = "1.0.0";
    public string TargetLanguage { get; set; } = "tr";
    public string? UnityVersion { get; set; }
    public string Backend { get; set; } = string.Empty;
    public int TotalEntries { get; set; }
    public int TranslatedEntries { get; set; }
    public int ApprovedEntries { get; set; }
    public double CompletionPercent { get; set; }
    public string Author { get; set; } = "MonRaido Game Translator";
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public List<string> IncludedFiles { get; set; } = [];
}

public sealed record PatchPackageResult(string ZipPath, int FilesIncluded, double CompletionPercent);

/// <summary>
/// Builds clean, shareable Turkish patch ZIP archives containing only the
/// translated files (no API keys, no game executables, no copyrighted fonts),
/// plus yama-bilgisi.json, KURULUM.md, and a one-click restore helper.
/// </summary>
public static class PatchPackageExporter
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    public static PatchPackageResult ExportZip(
        TranslationProject project,
        string outputZipPath,
        IEnumerable<(string SourceFilePath, string RelativeGamePath)> filesToInclude,
        string patchVersion = "1.0.0",
        string author = "MonRaido Game Translator")
    {
        ArgumentNullException.ThrowIfNull(project);
        var fullZipPath = Path.GetFullPath(outputZipPath);
        var outDir = Path.GetDirectoryName(fullZipPath);
        if (!string.IsNullOrEmpty(outDir))
        {
            Directory.CreateDirectory(outDir);
        }

        var total = project.Entries.Count;
        var approved = project.Entries.Count(e => e.Status == TranslationStatus.Approved && !string.IsNullOrWhiteSpace(e.TranslatedText));
        var translated = project.Entries.Count(e =>
            e.Status is TranslationStatus.Approved or TranslationStatus.MachineTranslated &&
            !string.IsNullOrWhiteSpace(e.TranslatedText));
        var pct = total > 0 ? Math.Round((double)translated / total * 100.0, 1) : 0.0;

        var validFiles = filesToInclude
            .Where(f => File.Exists(f.SourceFilePath) && !IsForbiddenForSharing(f.RelativeGamePath))
            .ToList();

        var metadata = new PatchPackageMetadata
        {
            GameName = string.IsNullOrWhiteSpace(project.ProjectName) ? project.Game.GameName : project.ProjectName,
            PatchVersion = patchVersion,
            TargetLanguage = project.TargetLanguage,
            UnityVersion = project.Game.EngineVersion,
            Backend = project.Game.UnityBackend.ToString(),
            TotalEntries = total,
            TranslatedEntries = translated,
            ApprovedEntries = approved,
            CompletionPercent = pct,
            Author = author,
            CreatedAt = DateTimeOffset.UtcNow,
            IncludedFiles = validFiles.Select(f => f.RelativeGamePath.Replace('\\', '/')).ToList()
        };

        var tempZip = fullZipPath + ".tmp";
        if (File.Exists(tempZip)) File.Delete(tempZip);

        try
        {
            using (var zip = ZipFile.Open(tempZip, ZipArchiveMode.Create))
            {
                WriteTextEntry(zip, "yama-bilgisi.json", JsonSerializer.Serialize(metadata, JsonOptions));
                WriteTextEntry(zip, "KURULUM.md", BuildInstallReadme(metadata));
                WriteTextEntry(zip, "kaldir.bat", BuildUninstallBat(metadata));

                foreach (var (sourceFile, relGamePath) in validFiles)
                {
                    var normalized = relGamePath.Replace('\\', '/').TrimStart('/');
                    zip.CreateEntryFromFile(sourceFile, $"dosyalari_oyuna_at/{normalized}", CompressionLevel.Optimal);
                }
            }

            File.Move(tempZip, fullZipPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempZip)) File.Delete(tempZip);
        }

        return new PatchPackageResult(fullZipPath, validFiles.Count, pct);
    }

    private static bool IsForbiddenForSharing(string relativePath)
    {
        var lower = relativePath.Replace('\\', '/').ToLowerInvariant();
        return lower.EndsWith("runtime_settings.ini", StringComparison.Ordinal) ||
               lower.EndsWith("fallback_tmp_font.bundle", StringComparison.Ordinal) ||
               lower.EndsWith(".exe", StringComparison.Ordinal) ||
               lower.EndsWith(".bak", StringComparison.Ordinal);
    }

    private static string BuildInstallReadme(PatchPackageMetadata meta)
    {
        var sb = new StringBuilder();
        sb.Append("# ").Append(meta.GameName).Append(" — Türkçe Yama v").AppendLine(meta.PatchVersion);
        sb.AppendLine();
        sb.Append("- **Unity Sürümü:** `").Append(meta.UnityVersion ?? "Bilinmiyor").AppendLine("`");
        sb.Append("- **Backend:** `").Append(meta.Backend).AppendLine("`");
        sb.Append("- **Çeviri Oranı:** %").Append(meta.CompletionPercent.ToString("F1")).Append(" (")
          .Append(meta.TranslatedEntries).Append('/').Append(meta.TotalEntries).Append(" satır, Onaylı: ")
          .Append(meta.ApprovedEntries).AppendLine(")");
        sb.Append("- **Hazırlayan:** ").AppendLine(meta.Author);
        sb.AppendLine();
        sb.AppendLine("## Kurulum");
        sb.AppendLine("1. Oyunun kurulu olduğu klasörü açın (`.exe` dosyasının bulunduğu yer).");
        sb.AppendLine("2. Değişecek dosyalar için **sonuna `.bak` ekleyerek** yedek almanız önerilir.");
        sb.AppendLine("3. `dosyalari_oyuna_at/` klasörünün **içindekileri** oyun klasörüne kopyalayıp üzerine yazın.");
        sb.AppendLine();
        sb.AppendLine("## Paket İçeriği");
        foreach (var file in meta.IncludedFiles)
        {
            sb.Append("- `").Append(file).AppendLine("`");
        }
        sb.AppendLine();
        sb.AppendLine("## Kaldırma (Orijinale Dönüş)");
        sb.AppendLine("- Eğer `.bak` yedekleriniz varsa `kaldir.bat` dosyasını oyun klasörüne kopyalayıp çalıştırarak tüm `.bak` dosyalarını otomatik geri yükleyebilirsiniz.");
        return sb.ToString();
    }

    private static string BuildUninstallBat(PatchPackageMetadata meta)
    {
        var sb = new StringBuilder();
        sb.AppendLine("@echo off");
        sb.AppendLine("chcp 65001 >nul");
        sb.Append("echo ").Append(meta.GameName).AppendLine(" - Orijinal .bak yedekleri geri yukleniyor...");
        foreach (var file in meta.IncludedFiles)
        {
            var winRel = file.Replace('/', '\\');
            sb.AppendLine($"if exist \"{winRel}.bak\" ( copy /y \"{winRel}.bak\" \"{winRel}\" >nul & del /q \"{winRel}.bak\" & echo Geri yuklendi: {winRel} )");
        }
        sb.AppendLine("echo Islem tamamlandi.");
        sb.AppendLine("pause");
        return sb.ToString();
    }

    private static void WriteTextEntry(ZipArchive zip, string entryName, string content)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }
}
