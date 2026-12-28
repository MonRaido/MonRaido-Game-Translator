namespace MonRaido.Core.Models;

public sealed class TranslationProject
{
    public int SchemaVersion { get; set; } = 1;
    public string ProjectName { get; set; } = string.Empty;
    public string SourceLanguage { get; set; } = "en";
    public string TargetLanguage { get; set; } = "tr";
    public GameInfo Game { get; set; } = new();
    public Dictionary<string, string> Glossary { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public List<TranslationEntry> Entries { get; set; } = [];
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
