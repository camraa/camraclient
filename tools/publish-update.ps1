# Publishes a client version on camra.fr/download (what the app's auto-update and the site's download button use).
#
#   ./tools/publish-update.ps1                 # exe of the GitHub release v<Version> (built by the CI from the tag)
#   ./tools/publish-update.ps1 -Local          # exe built here by ./build.ps1, GitHub is not used at all
#
# Uploads to <PiHost>:<WebRoot>/download/ :
#   CamraClient-<version>.exe  (immutable: the URL the app downloads, safe behind the Cloudflare cache)
#   CamraClient.exe            (stable link for the site)
#   camra-vscode.vsix          (VS Code extension of the same release; skipped with a warning when there is none)
#   CAMRA-<version>-*          (macOS and Linux, from the GitHub release only; skipped with a warning when they are not there),
#                              also as CAMRA-mac-apple-silicon.dmg, CAMRA-mac-intel.dmg, CAMRA-linux-x64.deb and .tar.gz for the site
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

# VS Code extension: an older release or a local build may not have it, the app is published all the same
$vsix = Join-Path $tmp "camra-vscode.vsix"
Remove-Item $vsix -ErrorAction SilentlyContinue
if ($Local) {
  if (Test-Path vscode/camra-vscode.vsix) { Copy-Item vscode/camra-vscode.vsix $vsix -Force }
} else {
  try { Invoke-WebRequest ($github -replace 'CamraClient\.exe$', 'camra-vscode.vsix') -OutFile $vsix -UseBasicParsing } catch { Remove-Item $vsix -ErrorAction SilentlyContinue }
}
$hasVsix = Test-Path $vsix
if (-not $hasVsix) { Write-Warning "Pas d'extension VS Code (camra-vscode.vsix) avec cette version : celle du site n'est pas changée." }

# macOS and Linux (desktop/): all of them or none. The .tar.gz are what the app downloads to update itself.
$desk = [ordered]@{ "osx-arm64" = "mac-apple-silicon"; "osx-x64" = "mac-intel"; "linux-x64" = "linux-x64" }
$deskFiles = @()
$platforms = [ordered]@{}
if (-not $Local) {
  try {
    foreach ($rid in $desk.Keys) {
      foreach ($ext in @("tar.gz", $(if ($rid -like "osx-*") { "dmg" } else { "deb" }))) {
        $f = "CAMRA-$Version-$($desk[$rid]).$ext"
        Invoke-WebRequest ($github -replace 'CamraClient\.exe$', $f) -OutFile (Join-Path $tmp $f) -UseBasicParsing
        $deskFiles += $f
      }
      $f = "CAMRA-$Version-$($desk[$rid]).tar.gz"
      $platforms[$rid] = [ordered]@{
        url     = "https://camra.fr/download/$f"
        mirrors = @($github -replace 'CamraClient\.exe$', $f)
        sha256  = (Get-FileHash (Join-Path $tmp $f) -Algorithm SHA256).Hash.ToLowerInvariant()
      }
    }
  } catch { $deskFiles = @(); $platforms = [ordered]@{} }
}
if ($deskFiles.Count -eq 0) { Write-Warning "Pas de version Mac et Linux avec cette version : celles du site ne sont pas changées, et ces apps ne verront pas de mise à jour." }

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
if ($deskFiles.Count -gt 0) { $manifest.platforms = $platforms }
$json = $manifest | ConvertTo-Json -Depth 5
$json | Set-Content version.json -Encoding utf8NoBOM
$json | Set-Content (Join-Path $tmp "version.json") -Encoding utf8NoBOM

$dest = "$WebRoot/download"
$stage = "camra-download-staging"
ssh $PiHost "mkdir -p ~/$stage $dest"
if ($LASTEXITCODE -ne 0) { throw "ssh $PiHost a échoué" }
$files = @($exe, (Join-Path $tmp "version.json"))
if ($hasVsix) { $files += $vsix }
foreach ($f in $deskFiles) { $files += (Join-Path $tmp $f) }
scp $files "${PiHost}:~/$stage/"
if ($LASTEXITCODE -ne 0) { throw "scp a échoué" }
$remote = @(
  "set -e",
  "cd ~/$stage",
  "echo '$sha  CamraClient-$Version.exe' | sha256sum -c -",
  "install -m 664 CamraClient-$Version.exe $dest/CamraClient-$Version.exe",
  "install -m 664 CamraClient-$Version.exe $dest/.CamraClient.exe.tmp && mv -f $dest/.CamraClient.exe.tmp $dest/CamraClient.exe",
  $(if ($hasVsix) { "install -m 664 camra-vscode.vsix $dest/.camra-vscode.vsix.tmp && mv -f $dest/.camra-vscode.vsix.tmp $dest/camra-vscode.vsix" } else { "true" }),
  $(if ($deskFiles.Count -gt 0) { ($deskFiles | ForEach-Object { $n = $_.Replace("-$Version-", "-"); "install -m 664 $_ $dest/$_ && install -m 664 $_ $dest/.$n.tmp && mv -f $dest/.$n.tmp $dest/$n" }) -join " && " } else { "true" }),
  "install -m 664 version.json $dest/.version.json.tmp && mv -f $dest/.version.json.tmp $dest/version.json",
  "rm -rf ~/$stage",
  "ls -la $dest"
) -join " && "
ssh $PiHost $remote
if ($LASTEXITCODE -ne 0) { throw "Installation sur le Pi échouée" }
Remove-Item $tmp -Recurse -Force
Write-Host "Publié : https://camra.fr/download/version.json -> $Version ($sha)"
Write-Host "Pense à committer version.json sur main (secours GitHub)."
