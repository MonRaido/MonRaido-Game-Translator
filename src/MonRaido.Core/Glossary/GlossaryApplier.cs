using System.Text;

namespace MonRaido.Core.Glossary;

public static class GlossaryApplier
{
    public static IReadOnlyDictionary<string, string> FindRelevantTerms(
        string sourceText,
        IReadOnlyDictionary<string, string> glossary)
    {
        var relevant = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(sourceText) || glossary.Count == 0)
        {
            return relevant;
        }

        foreach (var (term, translation) in glossary)
        {
            if (string.IsNullOrWhiteSpace(term) || string.IsNullOrWhiteSpace(translation))
            {
                continue;
            }

            if (sourceText.Contains(term, StringComparison.OrdinalIgnoreCase))
            {
                relevant[term] = translation;
            }
        }

        return relevant;
    }

    public static string BuildPromptInstructions(IReadOnlyDictionary<string, string> terms)
    {
        if (terms.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        sb.AppendLine("Use the following glossary translations consistently:");
        foreach (var (source, target) in terms)
        {
            sb.Append("- ").Append(source).Append(" => ").AppendLine(target);
        }

        return sb.ToString().TrimEnd();
    }
}
