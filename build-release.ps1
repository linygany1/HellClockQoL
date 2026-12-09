# Builds the mod, the install package (BepInEx + corlibs + mod) and the setup exe into .\release
param(
    [string]$GameDir = "D:\SteamLibrary\steamapps\common\Hell Clock",
    [string]$BepInExVersion = "5.4.23.6"
)
$ErrorActionPreference = "Stop"
Add-Type -AssemblyName System.IO.Compression.FileSystem
$root = $PSScriptRoot
$out = Join-Path $root "release"
$version = ([regex]::Match((Get-Content (Join-Path $root "Plugin.cs") -Raw), 'Version = "([^"]+)"')).Groups[1].Value

New-Item -ItemType Directory -Force $out | Out-Null
$bepZip = Join-Path $out "BepInEx_win_x64_$BepInExVersion.zip"
if (-not (Test-Path $bepZip)) {
    Invoke-WebRequest "https://github.com/BepInEx/BepInEx/releases/download/v$BepInExVersion/BepInEx_win_x64_$BepInExVersion.zip" -OutFile $bepZip
}

dotnet build (Join-Path $root "HellClockQoL.csproj") -c Release "-p:GameDir=$GameDir"
if ($LASTEXITCODE) { throw "mod build failed" }

$pkg = Join-Path $out "pkg"
if (Test-Path $pkg) { Remove-Item -Recurse -Force $pkg }
[System.IO.Compression.ZipFile]::ExtractToDirectory($bepZip, $pkg)
$ini = Join-Path $pkg "doorstop_config.ini"
(Get-Content $ini) -replace '^dll_search_path_override\s*=.*$', 'dll_search_path_override = BepInEx\corlibs' | Set-Content $ini -Encoding ASCII
New-Item -ItemType Directory -Force (Join-Path $pkg "BepInEx\corlibs"), (Join-Path $pkg "BepInEx\plugins") | Out-Null
# Full (unstripped) Mono corlibs: the game's own mscorlib is stripped and BepInEx can't run on it.
Copy-Item (Join-Path $GameDir "BepInEx\corlibs\*.dll") (Join-Path $pkg "BepInEx\corlibs")
Copy-Item (Join-Path $root "bin\Release\HellClockQoL.dll") (Join-Path $pkg "BepInEx\plugins")

$zip = Join-Path $out "HellClockQoL-$version.zip"
Remove-Item -Force -ErrorAction SilentlyContinue $zip, (Join-Path $out "package.zip")
# Entry names with "/" (Windows PowerShell 5.1 would write "\", which other unzip tools mishandle)
$archive = [System.IO.Compression.ZipFile]::Open($zip, "Create")
try {
    Get-ChildItem $pkg -Recurse -File -Force | ForEach-Object {
        $name = $_.FullName.Substring($pkg.Length + 1).Replace("\", "/")
        [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive, $_.FullName, $name) | Out-Null
    }
} finally { $archive.Dispose() }
Copy-Item $zip (Join-Path $out "package.zip")

dotnet build (Join-Path $root "Installer\Installer.csproj") -c Release "-p:Version=$version" "-p:PackageZip=$(Join-Path $out 'package.zip')"
if ($LASTEXITCODE) { throw "installer build failed" }
Copy-Item (Join-Path $root "Installer\bin\Release\HellClockQoL-Setup.exe") (Join-Path $out "HellClockQoL-Setup.exe")
Write-Host "Release files in $out"
