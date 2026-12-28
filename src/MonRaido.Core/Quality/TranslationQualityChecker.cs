using System.Text.RegularExpressions;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Core.Quality;

public sealed record QualityIssue(string EntryId, string Key, string Reason);

public sealed record QualityReport(int CheckedCount, int IssueCount, IReadOnlyList<QualityIssue> Issues);

/// <summary>
/// Audits translated entries for broken placeholders, leaked mask markers,
/// untranslated leftovers, and suspicious UI button length expansion.
/// </summary>
public static partial class TranslationQualityChecker
{
    [GeneratedRegex(@"\[\[\s*PH?\d+\s*\]\]", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex LeakedMarkerRegex();

    [GeneratedRegex(@"(<\/?[a-zA-Z][a-zA-Z0-9#=\-._\s""'%,()]*\/?>|\{\d+(?::[^}]+)?\}|%(?:\d+\$)?[+-0 #]*(?:\d+)?(?:\.\d+)?[sdifuxXeEgGcp%])", RegexOptions.Compiled)]
    private static partial Regex PlaceholderTagRegex();

    public static QualityReport Audit(TranslationProject project, bool markIssuesAsNeedsReview = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        var issues = new List<QualityIssue>();
        var checkedCount = 0;

        foreach (var entry in project.Entries)
        {
            if (entry.Status == TranslationStatus.Ignored || string.IsNullOrWhiteSpace(entry.TranslatedText))
            {
                continue;
            }

            checkedCount++;
            var reasons = InspectEntry(entry.SourceText, entry.TranslatedText);
            if (reasons.Count == 0)
            {
                continue;
            }

            var combined = string.Join("; ", reasons);
            issues.Add(new QualityIssue(entry.Id, entry.Key, combined));

            if (markIssuesAsNeedsReview && entry.Status != TranslationStatus.Approved)
            {
                entry.Status = TranslationStatus.NeedsReview;
                entry.UpdatedAt = DateTimeOffset.UtcNow;
            }
        }

        return new QualityReport(checkedCount, issues.Count, issues);
    }

    public static IReadOnlyList<string> InspectEntry(string source, string translated)
    {
        var reasons = new List<string>();

        if (LeakedMarkerRegex().IsMatch(translated))
        {
            reasons.Add("Maskeleme etiketi ([[P0]]/[[PH0]]) çeviride kalmış");
        }

        var sourceTags = PlaceholderTagRegex().Matches(source).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
        var targetTags = PlaceholderTagRegex().Matches(translated).Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal).ToList();
        if (!sourceTags.SequenceEqual(targetTags, StringComparer.Ordinal))
        {
            reasons.Add("Etiket/değişken uyuşmazlığı ({0}, %d, <color> vb.)");
        }

        var srcTrim = source.Trim();
        var dstTrim = translated.Trim();
        if (srcTrim.Length >= 5 && srcTrim.Any(char.IsLetter) &&
            string.Equals(srcTrim, dstTrim, StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("Kaynak ile birebir aynı (çevrilmemiş olabilir)");
        }

        if (srcTrim.Length <= 20 && srcTrim.Length >= 4 && dstTrim.Length > srcTrim.Length * 2.5 + 4)
        {
            reasons.Add("Kısa UI metni fazla uzamış (taşma riski)");
        }

        return reasons;
    }
}
