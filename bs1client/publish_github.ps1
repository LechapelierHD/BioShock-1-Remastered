# Après build du zip patch : release GitHub (comme RE8)
# Usage : .\publish_github.ps1 [-Version 1.0.1] [-Repo owner/name] [-Patches <dossier>]
param(
    [string]$Version = "",
    [string]$Repo = "LechapelierHD/BioShock-AP-site",
    [string]$Patches = ""
)

$ErrorActionPreference = "Stop"
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
if (-not $Patches) { $Patches = Join-Path $Here "Patchs" }
$Utf8 = New-Object Text.UTF8Encoding($false)

$feedPath = Join-Path $Patches "patches.json"
if (-not (Test-Path $feedPath)) { throw "No patches.json in $Patches" }
$feed = [IO.File]::ReadAllText($feedPath, $Utf8) | ConvertFrom-Json
$all = @($feed.patches | Where-Object { $_ })
if (-not $Version) { $Version = $feed.latest }
$entry = $all | Where-Object { $_.version -eq $Version } | Select-Object -First 1
if (-not $entry) { throw "Patch $Version not found in $feedPath." }
$zip = Join-Path $Patches $entry.file
if (-not (Test-Path $zip)) { throw "Missing file: $zip" }

$tag = "v$Version"
$existing = @()
$json = gh release list --repo $Repo --limit 100 --json tagName 2>$null
if ($LASTEXITCODE -eq 0 -and $json) { $existing = @(($json | ConvertFrom-Json) | ForEach-Object { $_.tagName }) }
$online = @($all | Where-Object {
    try { [version]$_.version -le [version]$Version } catch { $true }
})
$name = if ($entry.label) { $entry.label } else { $Version }
$webFeed = [ordered]@{ latest = $Version; patches = $online }
$stage = Join-Path $env:TEMP ("bs1ap_github_" + $Version)
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item -ItemType Directory -Force $stage | Out-Null
$stageFeed = Join-Path $stage "patches.json"
[IO.File]::WriteAllText($stageFeed, (ConvertTo-Json -InputObject $webFeed -Depth 6), $Utf8)

$notesPath = Join-Path $stage "notes.md"
$lines = @($entry.title, "") + @($entry.notes | ForEach-Object { "- " + $_ })
[IO.File]::WriteAllText($notesPath, ($lines -join "`n"), $Utf8)

$apworld = Join-Path (Split-Path $Here) "bs1ap\bioshock.apworld"
$upload = @($zip, $stageFeed)
if (Test-Path $apworld) {
    $apCopy = Join-Path $stage "bioshock.apworld"
    Copy-Item $apworld $apCopy -Force
    $upload += $apCopy
}

if ($existing -contains $tag) {
    gh release upload $tag @upload --repo $Repo --clobber
} else {
    gh release create $tag @upload --repo $Repo --title $name --notes-file $notesPath --latest
}
if ($LASTEXITCODE -ne 0) { throw "gh release failed." }
Remove-Item $stage -Recurse -Force
Write-Host "Patch $Version published on GitHub ($Repo, release $tag)." -ForegroundColor Green
