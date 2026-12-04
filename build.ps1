# Builds release/CamraClient.exe (single self-contained file)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet publish src/CamraClient.csproj -c Release -o dist
New-Item -ItemType Directory -Force release | Out-Null
Copy-Item dist/CamraClient.exe release/CamraClient.exe -Force
Get-Item release/CamraClient.exe | Select-Object Name, Length
