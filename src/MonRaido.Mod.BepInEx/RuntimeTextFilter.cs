using System;

namespace MonRaido.Mod.BepInEx;

/// <summary>
/// Filters runtime UI strings to avoid polluting missing_strings.txt with numbers,
/// timers, prices, coordinates, single characters, or already-translated Turkish strings.
/// </summary>
public static class RuntimeTextFilter
{
    public static bool ShouldCollect(string? text, int minLength = 2)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text!.Trim();
        if (trimmed.Length < minLength)
        {
            return false;
        }

        var hasLetter = false;
        var hasNonAsciiTurkish = false;
        for (var i = 0; i < trimmed.Length; i++)
        {
            var ch = trimmed[i];
            if (char.IsLetter(ch))
            {
                hasLetter = true;
                if (ch is 'ğ' or 'Ğ' or 'ü' or 'Ü' or 'ş' or 'Ş' or 'ı' or 'İ' or 'ö' or 'Ö' or 'ç' or 'Ç')
                {
                    hasNonAsciiTurkish = true;
                }
            }
        }

        // Ignore pure numbers/symbols like "12:45", "$99.90", "x4", etc.
        if (!hasLetter)
        {
            return false;
        }

        // Skip strings that already contain Turkish-specific characters.
        if (hasNonAsciiTurkish)
        {
            return false;
        }

        // Skip URLs and obvious file paths.
        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Skip extremely long debug/log blobs.
        if (trimmed.Length > 2000)
        {
            return false;
        }

        // Skip short code-like tokens with no spaces like "FPS:60" or "v1.0.2".
        if (IsVersionOrStatCounter(trimmed))
        {
            return false;
        }

        // Skip dynamic clock timestamps like "10:30 AM", "05:00 PM".
        if (IsClockTimestamp(trimmed))
        {
            return false;
        }

        // Skip pure numeric measurements/distances like "← 200m", "15.5 km", "60 fps".
        if (IsMeasurementCounter(trimmed))
        {
            return false;
        }

        return true;
    }

    private static bool IsClockTimestamp(string text)
    {
        if (text.Length < 4 || text.Length > 12)
        {
            return false;
        }

        var upper = text.ToUpperInvariant();
        if (!upper.EndsWith("AM", StringComparison.Ordinal) &&
            !upper.EndsWith("PM", StringComparison.Ordinal))
        {
            return false;
        }

        var core = upper.Substring(0, upper.Length - 2).Trim();
        var colon = core.IndexOf(':');
        if (colon <= 0 || colon >= core.Length - 1)
        {
            return false;
        }

        for (var i = 0; i < core.Length; i++)
        {
            if (i != colon && !char.IsDigit(core[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsMeasurementCounter(string text)
    {
        if (text.Length > 14)
        {
            return false;
        }

        // Strip directional arrows, signs, and spaces around digits.
        var digits = 0;
        var letterStart = -1;
        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (char.IsDigit(ch))
            {
                digits++;
            }
            else if (char.IsLetter(ch))
            {
                letterStart = i;
                break;
            }
            else if (ch is not (' ' or '.' or ',' or '+' or '-' or '←' or '→' or '↑' or '↓' or '$'))
            {
                return false;
            }
        }

        if (digits == 0 || letterStart < 0)
        {
            return false;
        }

        var unit = text.Substring(letterStart).Trim().ToLowerInvariant();
        return unit is "m" or "km" or "cm" or "mm" or "kg" or "g" or "s" or "ms" or "fps" or "h" or "min" or "sec";
    }

    private static bool IsVersionOrStatCounter(string text)
    {
        if (text.Length > 16 || text.IndexOf(' ') >= 0)
        {
            return false;
        }

        var letters = 0;
        var digits = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (char.IsLetter(text[i]))
            {
                letters++;
            }
            else if (char.IsDigit(text[i]))
            {
                digits++;
            }
        }

        // "v1.2.3", "x10", "00:05m"
        return digits > 0 && letters <= 2;
    }
}
