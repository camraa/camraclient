# Builds release/CamraClient.exe (single self-contained file).
# Publishing (camra.fr/download + version.json) is done by tools/publish-update.ps1.
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet publish src/CamraClient.csproj -c Release -o dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
New-Item -ItemType Directory -Force release | Out-Null
Copy-Item dist/CamraClient.exe release/CamraClient.exe -Force

Get-Item release/CamraClient.exe | Select-Object Name, Length
Write-Host "Pour publier la mise à jour sur camra.fr : ./tools/publish-update.ps1 -Local (cet exe) ou ./tools/publish-update.ps1 (exe de la release GitHub)"
