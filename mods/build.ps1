# Builds our two game mods and packs them for the launcher. Needs the .NET 10 SDK.
$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot
if (Test-Path dist) { Remove-Item dist -Recurse -Force }
$plugins = 'dist/stage/addons/counterstrikesharp/plugins'
dotnet publish Prefire/OpenPrefirePrac.csproj -c Release -o "$plugins/OpenPrefirePrac"
if ($LASTEXITCODE) { exit 1 }
dotnet publish Crossfire/EZGGCrossfire.csproj -c Release -o "$plugins/EZGGCrossfire"
if ($LASTEXITCODE) { exit 1 }
dotnet publish Bridge/EZGGBridge.csproj -c Release -o "$plugins/EZGGBridge"
if ($LASTEXITCODE) { exit 1 }
# SQLite ships for every platform; the server only needs Windows x64.
Get-ChildItem "$plugins/OpenPrefirePrac/runtimes" -Directory | Where-Object Name -ne 'win-x64' | Remove-Item -Recurse -Force
& "$env:SystemRoot\System32\tar.exe" -a -c -f dist/mods.zip -C dist/stage addons
if ($LASTEXITCODE) { exit 1 }
Write-Host "Packed mods.zip: $([math]::Round((Get-Item dist/mods.zip).Length / 1KB)) KB"
