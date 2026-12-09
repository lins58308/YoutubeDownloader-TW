# YoutubeDownloader 繁體中文版 — release packaging
# © 2026 林上恩
#
# Produces in dist\:
#   YoutubeDownloader-TW-v<ver>-portable.zip   unzip and run; everything stays in the folder
#   YoutubeDownloader-TW-v<ver>-setup.msi      per-user installer (no admin rights)
#   YoutubeDownloader-TW-v<ver>-DaVinciResolve-panel.msi   the Resolve Studio panel on its own
#   YoutubeDownloader-TW-ChromeExtension-v<ext>.zip   extension package for the stores
# FFmpeg, yt-dlp, gallery-dl, N_m3u8DL-RE and the Chrome extension are built into the exe
# (YoutubeDownloader.Payload), so nothing has to be downloaded on first start and nothing
# breaks if a helper is deleted: the app writes it back. The helpers are the official
# builds, cached in build\tools-cache (refreshed when older than a week) and embedded at
# publish time.
#
# Usage:  powershell -ExecutionPolicy Bypass -File build\package.ps1

param([switch]$Offline)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

$repo = Split-Path $PSScriptRoot -Parent
# .NET 10 SDK: $env:DOTNET_EXE, a private copy in %USERPROFILE%\dn, or dotnet on PATH
$dotnet = if ($env:DOTNET_EXE) { $env:DOTNET_EXE } elseif (Test-Path "$env:USERPROFILE\dn\dotnet.exe") { "$env:USERPROFILE\dn\dotnet.exe" } else { 'dotnet' }
$wix = Join-Path $repo '.tools\wix.exe'
$version = ([xml](Get-Content (Join-Path $repo 'Directory.Build.props') -Raw -Encoding UTF8)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$extVersion = (Get-Content (Join-Path $repo 'ChromeExtension\manifest.json') -Raw -Encoding UTF8 | ConvertFrom-Json).version

$dist = Join-Path $repo 'dist'
$staging = Join-Path $dist 'staging'
$app = Join-Path $staging 'app'
$cache = Join-Path $PSScriptRoot 'tools-cache'
$userAgent = @{ 'User-Agent' = 'YoutubeDownloader-TW-build' }

function Write-Step($text) { Write-Host "==> $text" -ForegroundColor Cyan }

function Save-Url($url, $path) {
    $temp = "$path.download"
    Invoke-WebRequest $url -OutFile $temp -Headers $userAgent -UseBasicParsing
    Move-Item $temp $path -Force
}

function Get-LatestAsset($repository, $pattern) {
    $release = Invoke-RestMethod "https://api.github.com/repos/$repository/releases/latest" -Headers $userAgent
    ($release.assets | Where-Object { $_.name -like $pattern } | Select-Object -First 1).browser_download_url
}

function Save-ExeFromZip($url, $entryName, $path) {
    $zip = "$path.zip"
    Save-Url $url $zip
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $archive = [IO.Compression.ZipFile]::OpenRead($zip)
    try {
        $entry = $archive.Entries | Where-Object { $_.Name -ieq $entryName } | Select-Object -First 1
        if (-not $entry) { throw "$entryName not found in $url" }
        [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $path, $true)
    } finally { $archive.Dispose(); Remove-Item $zip -Force }
}

# Zip with standard "/" entry names (Compress-Archive in Windows PowerShell writes "\",
# which store upload checks and non-Windows unzip tools reject)
function New-Zip($sourceDir, $zipPath, $prefix = '') {
    Add-Type -AssemblyName System.IO.Compression, System.IO.Compression.FileSystem
    if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
    $root = (Resolve-Path $sourceDir).Path.TrimEnd('\')
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        Get-ChildItem $root -Recurse -File | ForEach-Object {
            $name = $prefix + $_.FullName.Substring($root.Length + 1).Replace('\', '/')
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $name, 'Optimal')
        }
    } finally { $zip.Dispose() }
}
# ---- Helper programs (official builds) ----
$tools = [ordered]@{
    'yt-dlp.exe'      = { param($p) Save-Url 'https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe' $p }
    'gallery-dl.exe'  = { param($p) Save-Url 'https://github.com/gdl-org/builds/releases/latest/download/gallery-dl_windows.exe' $p }
    'N_m3u8DL-RE.exe' = { param($p) Save-ExeFromZip (Get-LatestAsset 'nilaoda/N_m3u8DL-RE' '*win-x64*.zip') 'N_m3u8DL-RE.exe' $p }
    'ffmpeg.exe'      = { param($p) Save-ExeFromZip 'https://github.com/Tyrrrz/FFmpegBin/releases/download/8.1/ffmpeg-windows-x64.zip' 'ffmpeg.exe' $p }
}

Write-Step 'Helper programs'
New-Item -ItemType Directory -Force $cache | Out-Null
foreach ($name in $tools.Keys) {
    $path = Join-Path $cache $name
    $fresh = (Test-Path $path) -and ((Get-Date) - (Get-Item $path).LastWriteTime).TotalDays -lt 7
    if ($fresh -or $Offline) {
        if (-not (Test-Path $path)) { throw "$name missing and -Offline was given" }
        Write-Host "    $name (cached)"
        continue
    }
    Write-Host "    $name (downloading official build)"
    & $tools[$name] $path
    (Get-Item $path).LastWriteTime = Get-Date
}

# ---- App ----
Write-Step "Publishing app v$version"
if (Test-Path $staging) { Remove-Item $staging -Recurse -Force }
& $dotnet publish (Join-Path $repo 'YoutubeDownloader\YoutubeDownloader.csproj') -c Release -o $app -nologo -v q
if ($LASTEXITCODE -ne 0) { throw 'publish failed' }
# The helpers are inside the exe; make sure they really got embedded
$exeSize = (Get-Item (Join-Path $app 'YoutubeDownloader.exe')).Length
if ($exeSize -lt 90MB) { throw "YoutubeDownloader.exe is only $([math]::Round($exeSize / 1MB)) MB: helpers not embedded" }

New-Item -ItemType Directory -Force $dist | Out-Null
Get-ChildItem $dist -Filter 'YoutubeDownloader-TW-*' | Remove-Item -Force

# ---- Portable ----
Write-Step 'Portable zip'
$portableRoot = Join-Path $staging 'portable\YoutubeDownloader-TW'
New-Item -ItemType Directory -Force $portableRoot | Out-Null
Copy-Item "$app\*" $portableRoot -Recurse
[IO.File]::WriteAllText((Join-Path $portableRoot 'portable.txt'), @"
可攜版標記檔 — YoutubeDownloader 繁體中文版 © 2026 林上恩

這個檔案在，程式就是「可攜版」：設定、瀏覽器登入資料、下載引擎都存在旁邊的 Data 資料夾，
整個資料夾可以放進隨身碟帶著走。FFmpeg 與下載引擎都內建在 YoutubeDownloader.exe 裡，
就算不小心刪掉 Data\tools 或 ChromeExtension，下次開啟程式會自動補回來。
刪掉這個檔案，程式改用一般安裝版的方式（資料存在 %LOCALAPPDATA%\YoutubeDownloader）。
"@, (New-Object Text.UTF8Encoding($true)))
$portableZip = Join-Path $dist "YoutubeDownloader-TW-v$version-portable.zip"
New-Zip $portableRoot $portableZip 'YoutubeDownloader-TW/'

# ---- Installer ----
Write-Step 'Installer (MSI)'
$licenseText = Get-Content (Join-Path $repo 'License.txt') -Raw -Encoding UTF8
# RTF for the wizard's license page: Big5 bytes as \'xx escapes with a Chinese (charset 136) font,
# which is what the installer's rich-text control renders reliably
$escaped = $licenseText.Replace('\', '\\').Replace('{', '\{').Replace('}', '\}').Replace("`r", '')
$big5 = [Text.Encoding]::GetEncoding(950)
$sb = New-Object Text.StringBuilder
foreach ($b in $big5.GetBytes($escaped)) {
    if ($b -eq 10) { [void]$sb.Append('\par ') }
    elseif ($b -gt 127) { [void]$sb.Append(("\'{0:x2}" -f $b)) }
    else { [void]$sb.Append([char]$b) }
}
$rtf = '{\rtf1\ansi\ansicpg950\deff0{\fonttbl{\f0\fnil\fcharset136 Microsoft JhengHei UI;}}\f0\fs18 ' + $sb.ToString() + '}'
$licenseRtf = Join-Path $staging 'License.rtf'
[IO.File]::WriteAllText($licenseRtf, $rtf, [Text.Encoding]::ASCII)

$msi = Join-Path $dist "YoutubeDownloader-TW-v$version-setup.msi"
& $wix build (Join-Path $PSScriptRoot 'Product.wxs') `
    -arch x64 -culture zh-TW `
    -ext WixToolset.UI.wixext -ext WixToolset.Util.wixext `
    -d "Version=$version" -d "SourceDir=$app" -d "RepoDir=$repo" -d "LicenseRtf=$licenseRtf" `
    -o $msi
if ($LASTEXITCODE -ne 0) { throw 'wix build failed' }
Remove-Item (Join-Path $dist '*.wixpdb') -ErrorAction SilentlyContinue

# ---- DaVinci Resolve panel installer (panel + its own copy of the app in bin\) ----
Write-Step 'DaVinci Resolve panel installer (MSI)'
$panel = Join-Path $staging 'resolve-panel'
New-Item -ItemType Directory -Force (Join-Path $panel 'bin') | Out-Null
Get-ChildItem (Join-Path $repo 'ResolvePlugin') -Force | Where-Object { $_.Name -ne 'WorkflowIntegration.node' } | Copy-Item -Destination $panel -Recurse
Copy-Item (Join-Path $app 'YoutubeDownloader.exe') (Join-Path $panel 'bin')
$panelMsi = Join-Path $dist "YoutubeDownloader-TW-v$version-DaVinciResolve-panel.msi"
& $wix build (Join-Path $PSScriptRoot 'ResolvePlugin.wxs') `
    -arch x64 -culture zh-TW `
    -ext WixToolset.UI.wixext `
    -d "Version=$version" -d "SourceDir=$panel" -d "RepoDir=$repo" -d "LicenseRtf=$licenseRtf" `
    -o $panelMsi
if ($LASTEXITCODE -ne 0) { throw 'wix build (panel) failed' }
Remove-Item (Join-Path $dist '*.wixpdb') -ErrorAction SilentlyContinue

# ---- Extension package (for the Chrome Web Store / Edge Add-ons upload forms) ----
Write-Step 'Extension package'
$extZip = Join-Path $dist "YoutubeDownloader-TW-ChromeExtension-v$extVersion.zip"
New-Zip (Join-Path $repo 'ChromeExtension') $extZip

Remove-Item $staging -Recurse -Force
Write-Step 'Done'
Get-ChildItem $dist -Filter 'YoutubeDownloader-TW-*' | Select-Object Name, @{ n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }
