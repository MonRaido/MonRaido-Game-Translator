# MonRaido.Mod.BepInEx

Unity oyunlarında **Mod Modu (Canlı / Runtime Hook)** için hem **Mono (BepInEx 5)** hem de **IL2CPP (BepInEx 6 BE + Il2CppInterop)** eklenti kaynaklarını içerir.

## Ortak Çekirdek (Test Edilebilir, Sıfır Bağımlılık)
- `RuntimeDictionary.cs`: `source=target` (XUnity.AutoTranslator uyumlu) UTF-8 sözlük okuyucu, `\\n` / `\\=` / `\\\\` doğru kaçış çözümü, geri besleme döngüsü koruması (`IsKnownTranslatedOutput`), canlı yeniden yükleme (`ReloadIfChanged`) ve eksik metin toplayıcı (`RecordMissing`).
- `RuntimeTextFilter.cs`: Sayı, saat, fiyat (`$99.90`), sürüm (`v1.0.2`), URL ve zaten Türkçe karakter içeren metinleri filtreleyip `missing_strings.txt` dosyasını temiz tutar.

Bu iki dosya `tests/MonRaido.Tests` tarafından doğrudan derlenip birim testlerinden geçirilir.

## Eklentiler
- **Mono (`MonRaidoTranslatorPlugin.cs`):** BepInEx 5.x (`netstandard2.0`) — `MonRaido.Mod.BepInEx.Mono.csproj.template` kullanın.
- **IL2CPP (`MonRaidoIl2CppPlugin.cs`):** BepInEx 6 BE + Il2CppInterop (`net6.0`) — `MonRaido.Mod.BepInEx.Il2Cpp.csproj.template` kullanın.
  - Hook noktaları: `TMPro.TMP_Text.set_text`, `UnityEngine.UI.Text.set_text`, `UnityEngine.UIElements.TextElement.set_text`.
  - `dictionary.tr.txt` dosyasını 2.5 saniyede bir kontrol edip oyun açıkken canlı yeniden yükler.
  - `fallback_tmp_font.bundle` varsa Türkçe karakter destekli yedek `TMP_FontAsset` olarak kaydeder.

## Hızlı Döngü (Özellikle Zor IL2CPP Oyunlar İçin)
1. `MonRaido.Cli mod-config "<oyun-klasörü>" "<çıktı>"` ile `BepInEx/config/MonRaido/` dosyalarını ve `KURULUM.md` rehberini üret.
2. Oyunu BepInEx 6 BE + eklentiyle çalıştır; ekranda görünen çevrilmemiş metinler `missing_strings.txt` dosyasına toplanır.
3. `MonRaido.Cli import-missing proje.json missing_strings.txt` ile yeni satırları projeye ekle.
4. `MonRaido.Cli translate proje.json --provider openai ...` ile etiketleri koruyarak Türkçeye çevir.
5. `MonRaido.Cli export-xunity proje.json "<oyun>/BepInEx/config/MonRaido/dictionary.tr.txt"` ile dışa aktar — oyun açıkken otomatik yenilenir!
