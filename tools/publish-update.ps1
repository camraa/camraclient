# Publishes a client version on camra.fr/download (what the app's auto-update and the site's download button use).
#
#   ./tools/publish-update.ps1                 # exe of the GitHub release v<Version> (built by the CI from the tag)
#   ./tools/publish-update.ps1 -Local          # exe built here by ./build.ps1, GitHub is not used at all
#   ./tools/publish-update.ps1 -Rollout 20     # 20 % of the customers first, then 50 %, then everybody, one day each if nothing
#                                                breaks: camra.fr does it by itself (rollout.js of camra-api, node rollout.js on the Pi)
#
# With -Rollout, version.json only gets a "next" block and the files with a fixed name wait in download/.next: the site, the
# announcements and version.json of this repository stay on the version of everybody until the end. Without it, a staged release
# still under way is replaced.
#
# Uploads to <PiHost>:<WebRoot>/download/ :
#   CamraClient-<version>.exe  (immutable: the URL the app downloads, safe behind the Cloudflare cache)
#   CamraClient.exe            (stable link for the site)
#   camra-vscode.vsix          (VS Code extension of the same release; skipped with a warning when there is none)
#   CAMRA-<version>-*          (macOS and Linux, from the GitHub release only; skipped with a warning when they are not there),
#                              also as CAMRA-mac-apple-silicon.dmg, CAMRA-mac-intel.dmg, CAMRA-linux-x64.deb and .tgz for the site
#   camra-jetbrains.zip        (plugin for the JetBrains IDEs, same rule)
#   camra-cli.tgz              (camra command for the terminal, installed with npm, same rule)
#   camra-ida.zip, camra-ghidra.zip  (plugins for IDA and Ghidra, same rule)
#   version.json               (manifest, written last so clients never see a manifest without its exe)
# and writes the same version.json at the repository root (fallback for clients that cannot reach camra.fr):
# commit it to main afterwards.
param(
  [string]$Version = "",
  [switch]$Local,
  [ValidateRange(0, 100)][int]$Rollout = 0,
  [string]$Notes = "",     # what is new, in French
  [string]$NotesEn = "",   # the same in English, shown by the app in every other language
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

# Extensions for the editors: an older release or a local build may not have them, the app is published all the same
$extensions = @()
foreach ($e in @(@{ name = "camra-vscode.vsix"; local = "vscode/camra-vscode.vsix" }, @{ name = "camra-jetbrains.zip"; local = "jetbrains/build/distributions/camra-jetbrains.zip" }, @{ name = "camra-cli.tgz"; local = "cli/camra-cli.tgz" }, @{ name = "camra-ida.zip"; local = "reverse/dist/camra-ida.zip" }, @{ name = "camra-ghidra.zip"; local = "reverse/dist/camra-ghidra.zip" })) {
  $file = Join-Path $tmp $e.name
  Remove-Item $file -ErrorAction SilentlyContinue
  if ($Local) {
    if (Test-Path $e.local) { Copy-Item $e.local $file -Force }
  } else {
    try { Invoke-WebRequest ($github -replace 'CamraClient\.exe$', $e.name) -OutFile $file -UseBasicParsing } catch { Remove-Item $file -ErrorAction SilentlyContinue }
  }
  if (Test-Path $file) { $extensions += $e.name } else { Write-Warning "Pas de $($e.name) avec cette version : celui du site n'est pas changé." }
}

# macOS and Linux (desktop/): all of them or none. The .tar.gz are what the app downloads to update itself,
# named .tgz on camra.fr: nginx answers 404 to any .gz there (backups must never be served).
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
        url     = "https://camra.fr/download/$($f -replace '\.tar\.gz$', '.tgz')"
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
if ($NotesEn -eq "" -and (Test-Path version.json)) {
  $prev = Get-Content version.json -Raw | ConvertFrom-Json
  if ($prev.version -eq $Version) { $NotesEn = "$($prev.notes_en)" }
}
if ($Notes -ne "" -and $NotesEn -eq "") { Write-Warning "Pas de -NotesEn : l'app n'affichera pas les nouveautés aux personnes qui ne l'utilisent pas en français." }
$manifest = [ordered]@{
  version = "$Version"
  url     = "https://camra.fr/download/CamraClient-$Version.exe"
  mirrors = $mirrors
  sha256  = $sha
  notes   = $Notes
  notes_en = $NotesEn
  date    = (Get-Date).ToString("yyyy-MM-dd")
}
if ($deskFiles.Count -gt 0) { $manifest.platforms = $platforms }
if ($Rollout -gt 0) {
  $live = (ssh $PiHost "cat $WebRoot/download/version.json") -join "`n" | ConvertFrom-Json
  if ($LASTEXITCODE -ne 0 -or -not $live.version) { throw "version.json illisible sur le Pi" }
  if ([version]$live.version -ge [version]$Version) { throw "La version $($live.version) est déjà en ligne pour tous : il faut une version plus récente que $Version." }
  $manifest.percent = $Rollout
  $manifest.since = (Get-Date).ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ")
  $live | Add-Member -NotePropertyName next -NotePropertyValue $manifest -Force
  $json = $live | ConvertTo-Json -Depth 6
} else {
  $json = $manifest | ConvertTo-Json -Depth 5
  $json | Set-Content version.json -Encoding utf8NoBOM
}
$json | Set-Content (Join-Path $tmp "version.json") -Encoding utf8NoBOM

$dest = "$WebRoot/download"
$fixed = if ($Rollout -gt 0) { "$dest/.next" } else { $dest }   # where the files with a fixed name go
$stage = "camra-download-staging"
ssh $PiHost "mkdir -p ~/$stage $dest"
if ($LASTEXITCODE -ne 0) { throw "ssh $PiHost a échoué" }
$files = @($exe, (Join-Path $tmp "version.json"))
foreach ($e in $extensions) { $files += Join-Path $tmp $e }
foreach ($f in $deskFiles) { $files += (Join-Path $tmp $f) }
scp $files "${PiHost}:~/$stage/"
if ($LASTEXITCODE -ne 0) { throw "scp a échoué" }
$remote = @(
  "set -e",
  "cd ~/$stage",
  "echo '$sha  CamraClient-$Version.exe' | sha256sum -c -",
  "rm -rf $dest/.next && mkdir -p $fixed",
  "install -m 664 CamraClient-$Version.exe $dest/CamraClient-$Version.exe",
  "install -m 664 CamraClient-$Version.exe $fixed/.CamraClient.exe.tmp && mv -f $fixed/.CamraClient.exe.tmp $fixed/CamraClient.exe"
)
foreach ($e in $extensions) { $remote += "install -m 664 $e $fixed/.$e.tmp && mv -f $fixed/.$e.tmp $fixed/$e" }
foreach ($f in $deskFiles) { $v = $f -replace '\.tar\.gz$', '.tgz'; $n = $v.Replace("-$Version-", "-"); $remote += "install -m 664 $f $dest/$v && install -m 664 $f $fixed/.$n.tmp && mv -f $fixed/.$n.tmp $fixed/$n" }
$remote = ($remote + @(
  "install -m 664 version.json $dest/.version.json.tmp && mv -f $dest/.version.json.tmp $dest/version.json",
  "rm -rf ~/$stage",
  "ls -la $dest"
)) -join " && "
ssh $PiHost $remote
if ($LASTEXITCODE -ne 0) { throw "Installation sur le Pi échouée" }
Remove-Item $tmp -Recurse -Force
if ($Rollout -gt 0) { Write-Host "Publié : $Version pour $Rollout % des clients ($sha). Suivi sur le Pi : cd ~/camra-api && node rollout.js"; return }
Write-Host "Publié : https://camra.fr/download/version.json -> $Version ($sha)"
Write-Host "Pense à committer version.json sur main (secours GitHub)."
