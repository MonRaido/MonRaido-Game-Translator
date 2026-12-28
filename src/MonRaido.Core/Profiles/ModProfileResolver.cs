using MonRaido.Core.Models;

namespace MonRaido.Core.Profiles;

public sealed record ProfileResolutionResult(
    ModProfile? Primary,
    IReadOnlyList<ModProfile> Alternatives,
    IReadOnlyList<string> Warnings,
    bool BlockedByAntiCheat);

public static class ModProfileResolver
{
    public static ProfileResolutionResult Resolve(GameInfo game, IEnumerable<ModProfile> profiles)
    {
        ArgumentNullException.ThrowIfNull(game);
        ArgumentNullException.ThrowIfNull(profiles);

        var warnings = new List<string>();
        if (game.HasAntiCheat)
        {
            var names = game.AntiCheatNames.Count > 0 ? string.Join(", ", game.AntiCheatNames) : "Bilinmeyen";
            warnings.Add($"Anti-cheat tespit edildi ({names}). Runtime mod enjeksiyonu önerilmez / engellendi.");
        }

        var matches = new List<(ModProfile Profile, int Score)>();

        foreach (var profile in profiles)
        {
            if (profile.Status == ModProfileStatus.Planned)
            {
                continue;
            }

            if (game.HasAntiCheat && profile.Mode == ModProfileMode.RuntimeMod)
            {
                continue;
            }

            var score = ComputeMatchScore(game, profile);
            if (score > 0)
            {
                matches.Add((profile, score));
            }
        }

        var ordered = matches
            .OrderByDescending(m => m.Score)
            .ThenBy(m => m.Profile.Status)
            .ThenByDescending(m => m.Profile.Priority)
            .Select(m => m.Profile)
            .ToList();

        if (ordered.Count == 0)
        {
            warnings.Add("Bu oyun için doğrudan eşleşen bir mod profili bulunamadı.");
            return new ProfileResolutionResult(null, [], warnings, game.HasAntiCheat);
        }

        var primary = ordered[0];
        var alternatives = ordered.Skip(1).ToList();

        if (primary.Status == ModProfileStatus.Template)
        {
            warnings.Add($"'{primary.Id}' profili şablon durumundadır (hazır derlenmiş payload DLL eklenmelidir).");
        }

        return new ProfileResolutionResult(primary, alternatives, warnings, game.HasAntiCheat);
    }

    private static int ComputeMatchScore(GameInfo game, ModProfile profile)
    {
        var rule = profile.Match;
        if (rule.EngineType != game.EngineType)
        {
            return 0;
        }

        var score = profile.Priority;

        if (!string.IsNullOrWhiteSpace(rule.GameNameContains))
        {
            if (!game.GameName.Contains(rule.GameNameContains, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            // Game-specific override always wins over generic engine profiles.
            score += 500;
        }

        if (rule.UnityBackend is not null)
        {
            if (game.UnityBackend != rule.UnityBackend)
            {
                return 0;
            }

            score += 100;
        }

        if (rule.Architecture is not null)
        {
            if (game.Architecture != rule.Architecture)
            {
                return 0;
            }

            score += 50;
        }

        if (!string.IsNullOrWhiteSpace(rule.UnityVersionPrefix))
        {
            if (string.IsNullOrWhiteSpace(game.EngineVersion) ||
                !game.EngineVersion.StartsWith(rule.UnityVersionPrefix, StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            score += 200;
        }

        if (!string.IsNullOrWhiteSpace(rule.RequiresTextExtension))
        {
            var hasMatch = game.TextFileCandidates.Any(c =>
                Path.GetExtension(c).Equals(rule.RequiresTextExtension, StringComparison.OrdinalIgnoreCase));
            if (!hasMatch)
            {
                return 0;
            }

            // Prefer clean static file mode when official XML/JSON/CSV language files exist.
            score += 150;
        }

        return score;
    }
}
