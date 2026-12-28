# MonRaido Mod Profiles

Bu klasör, MonRaido yükleyicisinin oyun türüne göre otomatik seçip kurduğu **ayrı ve izole mod paketlerini** içerir.

- `index.json`: Her profilin eşleşme kuralları (`EngineType`, `UnityBackend`, `Architecture`, `UnityVersionPrefix`, `RequiresTextExtension`, `GameNameContains`), önceliği ve durumu (`Ready` / `Template` / `Planned`).
- `unity-il2cpp-u6000-x64/payload/`: Unity 6 (`6000.x`) IL2CPP 64-bit için doğrulanmış **`v0.4.2`** oyun içi arayüzlü çoklu motor eklentisi (`F8` / `Alt+T`, NLLB / Google / OpenAI / DeepL / Offline).
- `unity-file-xml/` ve `unity-file-json-csv/`: Mod gerektirmeyen, yedekli statik dosya yaması profilleri.
- `unity-il2cpp-u2022-x64/`, `unity-il2cpp-u2021-x64/`, `unity-mono-bep5-x64/`, `unity-mono-bep5-x86/`: İleride ilgili DLL'ler derlenince `Status` alanı `Ready` yapılacak şablon profiller.
- `unreal-locres-pak/`: Planlanan Unreal Engine `.locres` + `~mods` `.pak` profili.

## CLI Kullanımı
```powershell
dotnet MonRaido.Cli.dll profiles
dotnet MonRaido.Cli.dll plan "D:\Games\BirOyun"
dotnet MonRaido.Cli.dll install-mod "D:\Games\BirOyun"
dotnet MonRaido.Cli.dll uninstall-mod "D:\Games\BirOyun"
```
