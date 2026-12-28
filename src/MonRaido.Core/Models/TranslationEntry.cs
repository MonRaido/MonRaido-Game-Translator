namespace MonRaido.Core.Models;

public sealed class TranslationEntry
{
    public string Id { get; set; } = string.Empty;
    public string Key { get; set; } = string.Empty;
    public string SourceFile { get; set; } = string.Empty;
    public string SourceText { get; set; } = string.Empty;
    public string? TranslatedText { get; set; }
    public string? Context { get; set; }
    public string SourceHash { get; set; } = string.Empty;
    public TranslationStatus Status { get; set; } = TranslationStatus.Untranslated;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
