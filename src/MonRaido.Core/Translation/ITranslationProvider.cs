namespace MonRaido.Core.Translation;

public sealed record TranslationRequest(
    IReadOnlyList<string> Texts,
    string SourceLanguage,
    string TargetLanguage,
    IReadOnlyDictionary<string, string>? Glossary = null,
    string? Context = null);

public interface ITranslationProvider
{
    string Name { get; }

    Task<IReadOnlyList<string>> TranslateBatchAsync(
        TranslationRequest request,
        CancellationToken cancellationToken = default);
}
