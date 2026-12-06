# Builds release/CamraClient.exe (single self-contained file) and version.json (update manifest).
# The manifest points at the GitHub release v<Version>: push the tag first (CI attaches the exe),
# then set sha256 in version.json to the release asset's hash (gh release view v<Version> --json assets).
param([string]$Notes = "")
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot
dotnet publish src/CamraClient.csproj -c Release -o dist
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed" }
New-Item -ItemType Directory -Force release | Out-Null
Copy-Item dist/CamraClient.exe release/CamraClient.exe -Force

$version = ([xml](Get-Content src/CamraClient.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
$sha = (Get-FileHash release/CamraClient.exe -Algorithm SHA256).Hash.ToLowerInvariant()
$manifest = [ordered]@{
  version = "$version"
  url     = "https://github.com/camraa/camraclient/releases/download/v$version/CamraClient.exe"
  sha256  = $sha
  notes   = $Notes
  date    = (Get-Date).ToString("yyyy-MM-dd")
}
$manifest | ConvertTo-Json | Set-Content version.json -Encoding utf8NoBOM
Get-Item release/CamraClient.exe | Select-Object Name, Length
Write-Host "version.json -> $version ($sha)"
