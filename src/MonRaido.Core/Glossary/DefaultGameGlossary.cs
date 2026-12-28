using MonRaido.Core.Models;

namespace MonRaido.Core.Glossary;

/// <summary>
/// Curated English -> Turkish game UI terminology dictionary so common buttons,
/// settings, and actions always receive natural, consistent Turkish instead of
/// literal machine translations (e.g. "Save Game" -> "Oyunu Kaydet", not "Oyunu kurtar").
/// </summary>
public static class DefaultGameGlossary
{
    public static IReadOnlyDictionary<string, string> EnglishToTurkish { get; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Play"] = "Oyna",
            ["Play Game"] = "Oyuna Başla",
            ["Start"] = "Başlat",
            ["Start Game"] = "Oyunu Başlat",
            ["New Game"] = "Yeni Oyun",
            ["Continue"] = "Devam Et",
            ["Resume"] = "Devam Et",
            ["Load"] = "Yükle",
            ["Load Game"] = "Oyunu Yükle",
            ["Save"] = "Kaydet",
            ["Save Game"] = "Oyunu Kaydet",
            ["Pause"] = "Duraklat",
            ["Pause Menu"] = "Duraklatma Menüsü",
            ["Settings"] = "Ayarlar",
            ["Options"] = "Seçenekler",
            ["Credits"] = "Emeği Geçenler",
            ["Quit"] = "Çıkış",
            ["Quit Game"] = "Oyundan Çık",
            ["Exit"] = "Çıkış",
            ["Exit Game"] = "Oyundan Çık",
            ["Main Menu"] = "Ana Menü",
            ["Back"] = "Geri",
            ["Next"] = "İleri",
            ["Previous"] = "Önceki",
            ["Close"] = "Kapat",
            ["Open"] = "Aç",
            ["Apply"] = "Uygula",
            ["Apply Settings"] = "Ayarları Uygula",
            ["Cancel"] = "İptal",
            ["Confirm"] = "Onayla",
            ["Accept"] = "Kabul Et",
            ["Decline"] = "Reddet",
            ["Reset"] = "Sıfırla",
            ["Reset to defaults"] = "Varsayılanlara Sıfırla",
            ["Default"] = "Varsayılan",
            ["Delete"] = "Sil",
            ["Remove"] = "Kaldır",
            ["Yes"] = "Evet",
            ["No"] = "Hayır",
            ["Retry"] = "Tekrar Dene",
            ["Loading"] = "Yükleniyor",
            ["Loading..."] = "Yükleniyor...",
            ["Loading scene..."] = "Sahne yükleniyor...",
            ["Drop"] = "Bırak",
            ["Place"] = "Yerleştir",
            ["Pick Up"] = "Al",
            ["Take"] = "Al",
            ["Take / Place"] = "Al / Yerleştir",
            ["Inspect"] = "İncele",
            ["Interact"] = "Etkileşime Geç",
            ["Use"] = "Kullan",
            ["Equip"] = "Kuşan",
            ["Rotate"] = "Döndür",
            ["Sell"] = "Sat",
            ["Buy"] = "Satın Al",
            ["Inventory"] = "Envanter",
            ["Map"] = "Harita",
            ["Shop"] = "Mağaza",
            ["Upgrade"] = "Geliştir",
            ["Repair"] = "Tamir Et",
            ["Unlock"] = "Kilidi Aç",
            ["Locked"] = "Kilitli",
            ["Get In"] = "Bin",
            ["Get Out"] = "İn",
            ["Enter vehicle"] = "Araca bin",
            ["Handbrake"] = "El Freni",
            ["Jump"] = "Zıpla",
            ["Crouch"] = "Eğil",
            ["Run"] = "Koş",
            ["Walk"] = "Yürü",
            ["Space"] = "Boşluk",
            ["Video"] = "Görüntü",
            ["Audio"] = "Ses",
            ["Game"] = "Oyun",
            ["Controls"] = "Kontroller",
            ["Controller"] = "Oyun Kolu",
            ["Key Bindings"] = "Tuş Atamaları",
            ["Resolution"] = "Çözünürlük",
            ["Display mode"] = "Ekran Modu",
            ["Fullscreen"] = "Tam Ekran",
            ["Windowed"] = "Pencere",
            ["Borderless fullscreen"] = "Kenarlıksız Tam Ekran",
            ["Graphics quality"] = "Grafik Kalitesi",
            ["Brightness"] = "Parlaklık",
            ["VSync"] = "Dikey Senkronizasyon",
            ["FPS Limit"] = "FPS Sınırı",
            ["Uncapped"] = "Sınırsız",
            ["Field of view"] = "Görüş Açısı",
            ["Aspect ratio"] = "En-Boy Oranı",
            ["Master volume"] = "Ana Ses",
            ["SFX volume"] = "Efekt Sesi",
            ["UI volume"] = "Arayüz Sesi",
            ["Music volume"] = "Müzik Sesi",
            ["Game language"] = "Oyun Dili",
            ["Interface language"] = "Arayüz Dili",
            ["Invert X axis"] = "X Eksenini Ters Çevir",
            ["Invert Y axis"] = "Y Eksenini Ters Çevir",
            ["On"] = "Açık",
            ["Off"] = "Kapalı",
            ["Low"] = "Düşük",
            ["Medium"] = "Orta",
            ["High"] = "Yüksek",
            ["Ultra"] = "Çok Yüksek",
            ["Stuck?"] = "Sıkıştın mı?",
            ["I'm stuck"] = "Sıkıştım",
            ["Bug report"] = "Hata Bildir",
            ["Report a Bug"] = "Hata Bildir",
            ["Hint"] = "İpucu",
            ["Warning"] = "Uyarı",
            ["Error"] = "Hata",
            ["Health and Safety Warning"] = "Sağlık ve Güvenlik Uyarısı"
        };

    public static int ApplyExactMatches(
        TranslationProject project,
        IReadOnlyDictionary<string, string>? customGlossary = null,
        bool overwriteMachineTranslated = true)
    {
        ArgumentNullException.ThrowIfNull(project);
        var updated = 0;

        foreach (var entry in project.Entries)
        {
            if (entry.Status == TranslationStatus.Ignored || string.IsNullOrWhiteSpace(entry.SourceText))
            {
                continue;
            }

            if (!overwriteMachineTranslated &&
                entry.Status is TranslationStatus.Approved or TranslationStatus.MachineTranslated)
            {
                continue;
            }

            if (entry.Status == TranslationStatus.Approved && !string.IsNullOrWhiteSpace(entry.TranslatedText))
            {
                continue;
            }

            var trimmed = entry.SourceText.Trim();
            string? match = null;

            if (customGlossary is not null && customGlossary.TryGetValue(trimmed, out var customHit))
            {
                match = customHit;
            }
            else if (EnglishToTurkish.TryGetValue(trimmed, out var defaultHit))
            {
                match = defaultHit;
            }

            if (string.IsNullOrWhiteSpace(match))
            {
                continue;
            }

            var target = PreserveOuterCaseAndWhitespace(entry.SourceText, match);
            if (!string.Equals(entry.TranslatedText, target, StringComparison.Ordinal))
            {
                entry.TranslatedText = target;
                entry.Status = TranslationStatus.Approved;
                entry.UpdatedAt = DateTimeOffset.UtcNow;
                updated++;
            }
        }

        if (updated > 0)
        {
            project.UpdatedAt = DateTimeOffset.UtcNow;
        }

        return updated;
    }

    private static string PreserveOuterCaseAndWhitespace(string source, string target)
    {
        var leading = source.Length - source.TrimStart().Length;
        var trailing = source.Length - source.TrimEnd().Length;
        var core = source.Trim();

        var adjusted = IsAllUpper(core)
            ? target.ToUpper(new System.Globalization.CultureInfo("tr-TR"))
            : target;

        return source[..leading] + adjusted + source[(source.Length - trailing)..];
    }

    private static bool IsAllUpper(string text)
    {
        var hasLetter = false;
        foreach (var ch in text)
        {
            if (!char.IsLetter(ch)) continue;
            hasLetter = true;
            if (!char.IsUpper(ch)) return false;
        }

        return hasLetter;
    }
}
