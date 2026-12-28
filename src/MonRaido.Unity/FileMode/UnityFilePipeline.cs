using MonRaido.Core.Models;
using MonRaido.Core.Storage;
using MonRaido.Unity.Scanning;

namespace MonRaido.Unity.FileMode;

public sealed record ExtractSummary(int FilesScanned, int EntriesExtracted, MergeSummary Merge);

public sealed record ApplySummary(int FilesPatched, int EntriesApplied);

public sealed class UnityFilePipeline
{
    private readonly IReadOnlyList<ITextExtractor> _extractors;
    private readonly UnityGameScanner _scanner;

    public UnityFilePipeline(IEnumerable<ITextExtractor>? extractors = null, UnityGameScanner? scanner = null)
    {
        _extractors = (extractors ?? [new JsonTextExtractor(), new CsvTextExtractor(), new XmlResourceExtractor()]).ToList();
        _scanner = scanner ?? new UnityGameScanner();
    }

    public ExtractSummary ExtractIntoProject(
        TranslationProject project,
        string gameDirectory,
        string? fileFilter = null)
    {
        ArgumentNullException.ThrowIfNull(project);
        var info = _scanner.Scan(gameDirectory);
        project.Game = info;
        if (string.IsNullOrWhiteSpace(project.ProjectName))
        {
            project.ProjectName = info.GameName;
        }

        var collected = new List<TranslationEntry>();
        var filesScanned = 0;

        foreach (var relativePath in info.TextFileCandidates)
        {
            if (!string.IsNullOrWhiteSpace(fileFilter) &&
                !relativePath.Contains(fileFilter, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var fullPath = Path.Combine(info.GameDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var extractor = _extractors.FirstOrDefault(e => e.CanHandle(fullPath));
            if (extractor is null || !File.Exists(fullPath))
            {
                continue;
            }

            var extracted = extractor.Extract(info.GameDirectory, fullPath);
            if (extracted.Count == 0)
            {
                continue;
            }

            collected.AddRange(extracted);
            filesScanned++;
        }

        var merge = ProjectStore.MergeEntries(project, collected);
        return new ExtractSummary(filesScanned, collected.Count, merge);
    }

    public ApplySummary ApplyProjectToGame(TranslationProject project, string gameDirectory, bool includeMachineTranslated = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        var fullGameDir = Path.GetFullPath(gameDirectory);

        var allowed = project.Entries
            .Where(e =>
                !string.IsNullOrWhiteSpace(e.TranslatedText) &&
                (e.Status == TranslationStatus.Approved ||
                 (includeMachineTranslated && e.Status == TranslationStatus.MachineTranslated)))
            .GroupBy(e => e.SourceFile, StringComparer.OrdinalIgnoreCase);

        var filesPatched = 0;
        var entriesApplied = 0;

        foreach (var group in allowed)
        {
            var fullPath = Path.Combine(fullGameDir, group.Key.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(fullPath))
            {
                continue;
            }

            var extractor = _extractors.FirstOrDefault(e => e.CanHandle(fullPath));
            if (extractor is null)
            {
                continue;
            }

            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var entry in group)
            {
                map[entry.Key] = entry.TranslatedText!;
            }

            BackupManager.EnsureBackup(fullGameDir, fullPath);
            var applied = extractor.ApplyTranslations(fullPath, map);
            if (applied > 0)
            {
                filesPatched++;
                entriesApplied += applied;
            }
        }

        return new ApplySummary(filesPatched, entriesApplied);
    }
}
