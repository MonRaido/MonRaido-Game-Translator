namespace MonRaido.Core.Translation.Providers;

/// <summary>
/// Dry-run provider for testing the extraction -> masking -> restore pipeline offline.
/// </summary>
public sealed class NoOpProvider(string prefix = "[TR] ") : ITranslationProvider
{
    public string Name => "NoOp (Dry-Run)";

    public Task<IReadOnlyList<string>> TranslateBatchAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default)
    {
        IReadOnlyList<string> results = request.Texts
            .Select(t => string.IsNullOrWhiteSpace(t) ? t : $"{prefix}{t}")
            .ToList();
        return Task.FromResult(results);
    }
}
