using System.Text.RegularExpressions;

namespace MonRaido.Unity.ModMode;

public sealed record TmpFontBundleRecommendation(
    string BundleName,
    string Reason,
    bool IsExactMatch);

/// <summary>
/// Maps a Unity engine version string to the closest TextMeshPro fallback bundle name
/// shipped in XUnity.AutoTranslator's TMP_Font_AssetBundles archive.
/// </summary>
public static partial class TmpFontBundleMatcher
{
    [GeneratedRegex(@"^(\d+)\.(\d+)", RegexOptions.Compiled)]
    private static partial Regex MajorMinorRegex();

    public static TmpFontBundleRecommendation Match(string? unityVersion)
    {
        if (string.IsNullOrWhiteSpace(unityVersion))
        {
            return new TmpFontBundleRecommendation(
                "arialuni_sdf_u2019",
                "Unity sürümü tespit edilemedi; en yaygın uyumlu varsayılan olarak arialuni_sdf_u2019 önerildi.",
                IsExactMatch: false);
        }

        var match = MajorMinorRegex().Match(unityVersion.Trim());
        if (!match.Success ||
            !int.TryParse(match.Groups[1].Value, out var major) ||
            !int.TryParse(match.Groups[2].Value, out var minor))
        {
            return new TmpFontBundleRecommendation(
                "arialuni_sdf_u2019",
                $"Sürüm biçimi tanınamadı ({unityVersion}); varsayılan paket önerildi.",
                IsExactMatch: false);
        }

        return major switch
        {
            5 => new TmpFontBundleRecommendation(
                "arialuni_sdf-u55to2017",
                $"Unity {major}.{minor} için 5.5–2017 uyumlu bundle önerildi.",
                IsExactMatch: true),
            2017 => new TmpFontBundleRecommendation(
                "arialuni_sdf-u55to2017",
                $"Unity {major}.{minor} için 5.5–2017 uyumlu bundle önerildi.",
                IsExactMatch: true),
            2018 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2018",
                $"Unity {major}.{minor} ile doğrudan eşleşiyor.",
                IsExactMatch: true),
            2019 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2019",
                $"Unity {major}.{minor} ile doğrudan eşleşiyor.",
                IsExactMatch: true),
            2020 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2020",
                $"Unity {major}.{minor} için 2020 bundle önerildi (arşivde yoksa u2019 denenebilir).",
                IsExactMatch: false),
            2021 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2021",
                $"Unity {major}.{minor} ile doğrudan eşleşiyor.",
                IsExactMatch: true),
            2022 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2022",
                $"Unity {major}.{minor} ile doğrudan eşleşiyor.",
                IsExactMatch: true),
            2023 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2022",
                $"Unity {major}.{minor} için en yakın uyumlu paket arialuni_sdf_u2022 (arşivde u2023/u6 varsa onu seçin).",
                IsExactMatch: false),
            >= 6000 => new TmpFontBundleRecommendation(
                "arialuni_sdf_u6000",
                $"Unity {major}.{minor} (Unity 6) için u6000 bundle önerildi (yoksa arşivdeki en güncel sürümü kullanın).",
                IsExactMatch: false),
            _ => new TmpFontBundleRecommendation(
                "arialuni_sdf_u2019",
                $"Unity {major}.{minor} için varsayılan paket önerildi.",
                IsExactMatch: false)
        };
    }
}
