param(
    [string]$Version = "0.5.0",
    [string]$GitHubRepo = "MonRaido/MonRaido-Game-Translator"
)

$ErrorActionPreference = "Stop"
$ProgressPreference = "SilentlyContinue"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = Split-Path -Parent $PSScriptRoot
$dist = Join-Path $root "dist"

if (Test-Path $dist) {
    Remove-Item -LiteralPath $dist -Recurse -Force
}
New-Item -ItemType Directory -Path $dist | Out-Null

# 1. Build standalone mod-profiles zip + SHA-256 (small ~100 KB release asset)
$profilesDir = Join-Path $root "mod-profiles"
$profilesZip = Join-Path $dist "mod-profiles-v$Version.zip"
$profilesSha = Join-Path $dist "mod-profiles-v$Version.sha256"

if (-not (Test-Path (Join-Path $profilesDir "index.json"))) {
    throw "mod-profiles/index.json bulunamadi: $profilesDir"
}

[System.IO.Compression.ZipFile]::CreateFromDirectory($profilesDir, $profilesZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$hash = (Get-FileHash -LiteralPath $profilesZip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $profilesSha -Value "$hash  mod-profiles-v$Version.zip" -Encoding Ascii

# 2. Publish MonRaido.App (excludes ufont/, Cache/, projects/, *.pdb)
$publishDir = Join-Path $dist "app-stage"
dotnet publish (Join-Path $root "src\MonRaido.App\MonRaido.App.csproj") `
    -c Release `
    --no-restore `
    --self-contained false `
    -m:1 `
    -p:UseSharedCompilation=false `
    -p:Version=$Version `
    -p:DebugType=none `
    -p:DebugSymbols=false `
    -o $publishDir | Out-Host
if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $publishDir "MonRaido.App.exe"))) {
    throw "dotnet publish basarisiz oldu (exit code: $LASTEXITCODE)."
}

# Embed local mod-profiles copy for offline first run
Copy-Item -LiteralPath $profilesDir -Destination (Join-Path $publishDir "mod-profiles") -Recurse -Force

# Write updater.json
$updaterJson = @{
    gitHubRepo = $GitHubRepo
    checkOnStartup = ($GitHubRepo -ne "")
    profilesAssetPrefix = "mod-profiles"
} | ConvertTo-Json -Depth 3
Set-Content -LiteralPath (Join-Path $publishDir "updater.json") -Value $updaterJson -Encoding UTF8

# Create empty Cache\Fonts & Cache\UnrealFonts folders with short Turkish README
$cacheDir = Join-Path $publishDir "Cache"
New-Item -ItemType Directory -Path (Join-Path $cacheDir "Fonts") -Force | Out-Null
New-Item -ItemType Directory -Path (Join-Path $cacheDir "UnrealFonts") -Force | Out-Null
Set-Content -LiteralPath (Join-Path $cacheDir "Fonts\BENI_OKU.txt") -Encoding UTF8 -Value @"
Unity TextMeshPro fallback font paketlerini (TMP_Font_AssetBundles) bu klasore atabilirsiniz.
Orijinal kaynak: https://github.com/bbepis/XUnity.AutoTranslator/releases
"@
Set-Content -LiteralPath (Join-Path $cacheDir "UnrealFonts\BENI_OKU.txt") -Encoding UTF8 -Value @"
Unreal Engine icin Turkce destekli .ttf / .otf / .ufont font dosyalarini (or. NotoSans-Regular.ttf veya DroidSansFallback.ufont) bu klasore atabilirsiniz.
"@

# Zip app package + SHA-256
$appZip = Join-Path $dist "MonRaido-Game-Translator-v$Version-win-x64.zip"
$appSha = Join-Path $dist "MonRaido-Game-Translator-v$Version-win-x64.sha256"
[System.IO.Compression.ZipFile]::CreateFromDirectory($publishDir, $appZip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
$appHash = (Get-FileHash -LiteralPath $appZip -Algorithm SHA256).Hash.ToLowerInvariant()
Set-Content -LiteralPath $appSha -Value "$appHash  MonRaido-Game-Translator-v$Version-win-x64.zip" -Encoding Ascii
Remove-Item -LiteralPath $publishDir -Recurse -Force

Write-Host ""
Write-Host "=== Release paketleri hazir ($dist) ===" -ForegroundColor Green
Get-ChildItem -LiteralPath $dist -File | ForEach-Object {
    "{0} ({1:N1} KB)" -f $_.Name, ($_.Length / 1KB)
}
