# MonRaido Game Translator

Unity ve Unreal Engine oyunlarını **hem canlı mod (BepInEx)** hem de **statik dosya / paket yaması** ile Türkçeye çevirmek için geliştirilmiş `.NET 10` masaüstü uygulaması (`WPF`) ve CLI aracı.

> **Sürüm:** `v0.5.0` • **Varsayılan Çeviri Motoru:** `GoogleFree` (Docker/API anahtarı gerekmez) • **Depo:** `https://github.com/MonRaido/MonRaido-Game-Translator`

## Özellikler

### Unity Desteği (Mono & IL2CPP)
- **Otomatik Analiz & Tek Yükleyici:** Unity sürümü, `Mono` / `IL2CPP` backend, `x86` / `x64` mimari ve anti-cheat tespiti.
- **Canlı Mod (BepInEx 5 / 6 BE):**
  - Oyun içi panel (`F8` / `Alt+T`), canlı **Orijinal ↔ Çeviri** geçişi (`F9` / `Alt+O`).
  - Çoklu motor: **Google Translate (Free — varsayılan)**, **NLLB (yerel Docker API)**, **OpenAI / Gemini / Ollama uyumlu API**, **DeepL**, **Offline**.
  - Yerel **`Cache\`** klasöründen manifestli BepInEx `.zip` kurulumu ve temiz kaldırma.
  - Anti-cheat tespit edilen oyunlarda runtime mod kurulumu otomatik engellenir.
- **Dosya & Bundle Modu:**
  - `XML`, `JSON`, `CSV` çıkarma, delta-merge ve yan yana `.bak` yedekli uygulama/geri alma.
  - **`AssetsTools.NET`** ile Unity Localization Addressables `.bundle` (`StringTable`) okuma ve LZ4 geri paketleme + `catalog.json` CRC yaması.

### Unreal Engine Desteği (UE4 / UE5)
- **`CUE4Parse`** ile klasik `.pak` ve UE5 IoStore (`.utoc` / `.ucas`) içinden `<Oyun>/Content/Localization/` `.locres` listeleme ve çıkarma.
- Saf C# `LocresCodec` (v0–v3) ve `UnrealPakWriter` ile orijinal dosyalara dokunmadan `Content\Paks\~mods\zzz_MonRaido_TR_P.pak` üretimi.
- **Hedef dil yuvası seçimi:** İngilizceyi koruyup başka bir varsayılan dil yuvasının (ör. `de`, `fr`, `ru`) üzerine yazabilme (`--target-culture`).
- **Opsiyonel `.ufont` override:** Gerektiğinde `Content/Fonts/*.ufont` dosyasını Türkçe destekli `.ttf`/`.otf`/`.ufont` ile değiştirme.

### Çeviri Kalitesi, Elle AI & Paylaşım
- **`Elle AI Çeviri` sekmesi:** Karakter limiti ve özel ayraç (`---`, `===`, `|||`, `###`, `[SEP]`, özel) seçerek metinleri **Gemini / ChatGPT / Claude** için parçalara bölme; geri yapıştırıldığında **ayraçla ayrılan nesne sayısı birebir eşit** olmadan uygulama yapmayan güvenli doğrulama ve canlı sayaç.
- **Çeviri Editörü:** Sanallaştırılmış tablo, arama/filtre, yerleşik oyun sözlüğü, kalite kontrol (`{0}`, `%d`, `<tag>`, taşma kontrolü).
- **Paylaşılabilir Yama (`.zip`):** `runtime_settings.ini`, `.bak`, `.exe` gibi özel dosyaları hariç tutarak temiz yama paketi oluşturma.
- **GitHub Güncellemeleri:** Uygulama sürümü kontrolü ve SHA-256 doğrulamalı `mod-profiles*.zip` güncellemesi (`updater.json`).

## Hızlı Kurulum (Release Kullanıcıları)
1. [Releases](https://github.com/MonRaido/MonRaido-Game-Translator/releases) sayfasından `MonRaido-Game-Translator-v0.5.0-win-x64.zip` paketini indirip çıkarın.
2. [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) kurulu olmalıdır.
3. Unity canlı mod kullanacaksanız uygun BepInEx `.zip` dosyasını `Cache\` klasörüne atın.
4. *(Opsiyonel)* Türkçe karakterler kare çıkarsa:
   - Unity için `TMP_Font_AssetBundles` dosyasını [XUnity.AutoTranslator Releases](https://github.com/bbepis/XUnity.AutoTranslator/releases) üzerinden indirip `Cache\Fonts\` klasörüne koyun. *(Telifli fontlar bu depoda dağıtılmaz.)*
   - Unreal için açık lisanslı Türkçe `.ttf` / `.otf` / `.ufont` dosyasını `Cache\UnrealFonts\` klasörüne koyun.

## Kaynak Koddan Derleme

```powershell
dotnet build MonRaidoTranslator.sln
dotnet run --project tests/MonRaido.Tests
dotnet run --project src/MonRaido.App
```

Release paketlerini (`MonRaido-Game-Translator-vX.Y.Z-win-x64.zip`, `mod-profiles-vX.Y.Z.zip` ve `.sha256`) üretmek için:

```powershell
.\scripts\build-release.ps1 -Version "0.5.0" -GitHubRepo "MonRaido/MonRaido-Game-Translator"
```

## Lisans

Bu proje **ticari olmayan kullanım** lisansıyla ([LICENSE](LICENSE)) korunmaktadır. Ücretsiz ve kişisel kullanım serbesttir; **ücretli satış, abonelik veya ticari yeniden dağıtım izinsiz yasaktır.**
