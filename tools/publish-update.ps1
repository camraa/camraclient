# Publishes a client version on camra.fr/download (what the app's auto-update and the site's download button use).
#
#   ./tools/publish-update.ps1                 # exe of the GitHub release v<Version> (built by the CI from the tag)
#   ./tools/publish-update.ps1 -Local          # exe built here by ./build.ps1, GitHub is not used at all
#
# Uploads to <PiHost>:<WebRoot>/download/ :
#   CamraClient-<version>.exe  (immutable: the URL the app downloads, safe behind the Cloudflare cache)
#   CamraClient.exe            (stable link for the site)
#   version.json               (manifest, written last so clients never see a manifest without its exe)
# and writes the same version.json at the repository root (fallback for clients that cannot reach camra.fr):
# commit it to main afterwards.
param(
  [string]$Version = "",
  [switch]$Local,
  [string]$Notes = "",
  [string]$PiHost = "camra@192.168.8.191",
  [string]$WebRoot = "/var/www/html"
)
$ErrorActionPreference = "Stop"
Set-Location (Split-Path $PSScriptRoot -Parent)

if ($Version -eq "") {
  $Version = ([xml](Get-Content src/CamraClient.csproj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1
}
$tmp = Join-Path ([IO.Path]::GetTempPath()) "camra-publish-$Version"
New-Item -ItemType Directory -Force $tmp | Out-Null
$exe = Join-Path $tmp "CamraClient-$Version.exe"
$github = "https://github.com/camraa/camraclient/releases/download/v$Version/CamraClient.exe"

if ($Local) {
  if (-not (Test-Path release/CamraClient.exe)) { throw "release/CamraClient.exe absent : lance d'abord ./build.ps1" }
  Copy-Item release/CamraClient.exe $exe -Force
  $mirrors = @()
} else {
  Write-Host "Téléchargement de $github"
  Invoke-WebRequest $github -OutFile $exe -UseBasicParsing
  $mirrors = @($github)
}
if ((Get-Item $exe).Length -lt 5MB) { throw "Exe trop petit, publication annulée." }

$sha = (Get-FileHash $exe -Algorithm SHA256).Hash.ToLowerInvariant()
if ($Notes -eq "" -and (Test-Path version.json)) {
  $prev = Get-Content version.json -Raw | ConvertFrom-Json
  if ($prev.version -eq $Version) { $Notes = $prev.notes }
}
$manifest = [ordered]@{
  version = "$Version"
  url     = "https://camra.fr/download/CamraClient-$Version.exe"
  mirrors = $mirrors
  sha256  = $sha
  notes   = $Notes
  date    = (Get-Date).ToString("yyyy-MM-dd")
}
$json = $manifest | ConvertTo-Json
$json | Set-Content version.json -Encoding utf8NoBOM
$json | Set-Content (Join-Path $tmp "version.json") -Encoding utf8NoBOM

$dest = "$WebRoot/download"
$stage = "camra-download-staging"
ssh $PiHost "mkdir -p ~/$stage $dest"
if ($LASTEXITCODE -ne 0) { throw "ssh $PiHost a échoué" }
scp $exe (Join-Path $tmp "version.json") "${PiHost}:~/$stage/"
if ($LASTEXITCODE -ne 0) { throw "scp a échoué" }
$remote = @(
  "set -e",
  "cd ~/$stage",
  "echo '$sha  CamraClient-$Version.exe' | sha256sum -c -",
  "install -m 664 CamraClient-$Version.exe $dest/CamraClient-$Version.exe",
  "install -m 664 CamraClient-$Version.exe $dest/.CamraClient.exe.tmp && mv -f $dest/.CamraClient.exe.tmp $dest/CamraClient.exe",
  "install -m 664 version.json $dest/.version.json.tmp && mv -f $dest/.version.json.tmp $dest/version.json",
  "rm -rf ~/$stage",
  "ls -la $dest"
) -join " && "
ssh $PiHost $remote
if ($LASTEXITCODE -ne 0) { throw "Installation sur le Pi échouée" }
Remove-Item $tmp -Recurse -Force
Write-Host "Publié : https://camra.fr/download/version.json -> $Version ($sha)"
Write-Host "Pense à committer version.json sur main (secours GitHub)."
