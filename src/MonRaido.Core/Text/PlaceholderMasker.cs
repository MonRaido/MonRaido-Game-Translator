using System.Text.RegularExpressions;

namespace MonRaido.Core.Text;

public sealed record MaskedText(string Text, IReadOnlyList<string> Tokens);

/// <summary>
/// Masks rich-text tags, format placeholders, and escaped control sequences so
/// AI/MT translators do not corrupt game strings.
/// </summary>
public static partial class PlaceholderMasker
{
    [GeneratedRegex(
        @"(<\/?[a-zA-Z][a-zA-Z0-9#=\-._\s""'%,()]*\/?>|\{\d+(?::[^}]+)?\}|\{[a-zA-Z_][a-zA-Z0-9_.-]*\}|%(?:\d+\$)?[+-0 #]*(?:\d+)?(?:\.\d+)?[sdifuxXeEgGcp%]|\\[nrt""'\\]|[\r\n\t]+)",
        RegexOptions.Compiled)]
    private static partial Regex TokenRegex();

    public static MaskedText Mask(string input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return new MaskedText(input ?? string.Empty, []);
        }

        var tokens = new List<string>();
        var masked = TokenRegex().Replace(input, match =>
        {
            var index = tokens.Count;
            tokens.Add(match.Value);
            return $"[[PH{index}]]";
        });

        return new MaskedText(masked, tokens);
    }

    public static string Restore(MaskedText masked, string translated)
    {
        if (masked.Tokens.Count == 0 || string.IsNullOrEmpty(translated))
        {
            return translated ?? string.Empty;
        }

        var result = translated;
        for (var i = 0; i < masked.Tokens.Count; i++)
        {
            var marker = $"[[PH{i}]]";
            result = result.Replace(marker, masked.Tokens[i], StringComparison.OrdinalIgnoreCase);
        }

        return result;
    }

    public static IReadOnlyList<string> FindMissingMarkers(MaskedText masked, string translated)
    {
        var missing = new List<string>();
        for (var i = 0; i < masked.Tokens.Count; i++)
        {
            var marker = $"[[PH{i}]]";
            if (!translated.Contains(marker, StringComparison.OrdinalIgnoreCase))
            {
                missing.Add(masked.Tokens[i]);
            }
        }

        return missing;
    }
}
