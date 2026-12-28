using MonRaido.Core.Glossary;
using MonRaido.Core.Models;
using MonRaido.Core.Text;

namespace MonRaido.Core.Translation;

public sealed record TranslationRunResult(int TranslatedCount, int SkippedCount, int WarningCount);

public sealed class TranslationPipeline(ITranslationProvider provider)
{
    public async Task<TranslationRunResult> TranslatePendingAsync(
        TranslationProject project,
        int batchSize = 25,
        bool overwriteExisting = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(project);
        if (batchSize <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(batchSize), "Batch size must be positive.");
        }

        var pending = project.Entries
            .Where(e => e.Status != TranslationStatus.Ignored &&
                        !string.IsNullOrWhiteSpace(e.SourceText) &&
                        (overwriteExisting ||
                         e.Status is TranslationStatus.Untranslated or TranslationStatus.NeedsReview ||
                         string.IsNullOrWhiteSpace(e.TranslatedText)))
            .ToList();

        var skipped = project.Entries.Count - pending.Count;
        var translatedCount = 0;
        var warningCount = 0;

        for (var offset = 0; offset < pending.Count; offset += batchSize)
        {
            var chunk = pending.Skip(offset).Take(batchSize).ToList();
            var maskedChunk = chunk.Select(e => PlaceholderMasker.Mask(e.SourceText)).ToList();

            var relevantGlossary = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var entry in chunk)
            {
                foreach (var (k, v) in GlossaryApplier.FindRelevantTerms(entry.SourceText, project.Glossary))
                {
                    relevantGlossary.TryAdd(k, v);
                }
            }

            var request = new TranslationRequest(
                Texts: maskedChunk.Select(m => m.Text).ToList(),
                SourceLanguage: project.SourceLanguage,
                TargetLanguage: project.TargetLanguage,
                Glossary: relevantGlossary);

            var outputs = await provider.TranslateBatchAsync(request, cancellationToken);

            for (var i = 0; i < chunk.Count; i++)
            {
                var entry = chunk[i];
                var masked = maskedChunk[i];
                var rawOutput = outputs[i];
                var missing = PlaceholderMasker.FindMissingMarkers(masked, rawOutput);

                entry.TranslatedText = PlaceholderMasker.Restore(masked, rawOutput);
                entry.Status = missing.Count == 0
                    ? TranslationStatus.MachineTranslated
                    : TranslationStatus.NeedsReview;
                entry.UpdatedAt = DateTimeOffset.UtcNow;

                translatedCount++;
                if (missing.Count > 0)
                {
                    warningCount++;
                }
            }
        }

        project.UpdatedAt = DateTimeOffset.UtcNow;
        return new TranslationRunResult(translatedCount, skipped, warningCount);
    }
}
