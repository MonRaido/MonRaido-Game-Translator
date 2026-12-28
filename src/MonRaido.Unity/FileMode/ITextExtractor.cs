using MonRaido.Core.Models;

namespace MonRaido.Unity.FileMode;

public interface ITextExtractor
{
    bool CanHandle(string filePath);

    IReadOnlyList<TranslationEntry> Extract(string gameDirectory, string filePath);

    int ApplyTranslations(string filePath, IReadOnlyDictionary<string, string> translationsByKey);
}
