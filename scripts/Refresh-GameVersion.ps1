#Requires -Version 7.0
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$GameDir = $env:PROBABLY_STOLEN_FULL_DIR,
    [ValidateSet('Auto', 'Stable', 'Beta')][string]$Track = 'Auto',
    [switch]$Apply,
    [switch]$DryRun,
    [switch]$ReplaceSameVersion
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$release = Join-Path $root 'release'
. (Join-Path $PSScriptRoot 'LayoutProfiles.ps1')
if ($Apply -and $DryRun) { throw 'Choose either -Apply or -DryRun.' }
if (!$GameDir) {
    $props = Join-Path $root 'src/ProbablyStolenTools/local.props'
    if (Test-Path -LiteralPath $props) { $GameDir = ([xml](Get-Content -LiteralPath $props -Raw)).Project.PropertyGroup.GameDir }
}
if (!$GameDir) { throw 'Pass -GameDir or set it in local.props.' }
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path
$game = Get-LayoutGameIdentity $GameDir

$steamApps = Split-Path -Parent (Split-Path -Parent $GameDir)
$appManifest = Join-Path $steamApps 'appmanifest_4348910.acf'
$build = $null
if (Test-Path -LiteralPath $appManifest -PathType Leaf) {
    $acf = Get-Content -LiteralPath $appManifest -Raw
    $folder = [regex]::Match($acf, '(?im)^\s*"installdir"\s+"([^"]+)"').Groups[1].Value
    $canonical = Join-Path $steamApps "common/$folder"
    if ($folder -and [IO.Path]::GetFullPath($canonical) -eq $GameDir) {
        $build = [regex]::Match($acf, '(?im)^\s*"buildid"\s+"([0-9]+)"').Groups[1].Value
        $targetBuild = [regex]::Match($acf, '(?im)^\s*"TargetBuildID"\s+"([0-9]+)"').Groups[1].Value
        if ($targetBuild -and $targetBuild -ne '0' -and $targetBuild -ne $build) {
            throw "Steam is changing builds ($build -> $targetBuild); retry after it finishes."
        }
        $branch = @([regex]::Matches($acf, '(?im)^\s*"BetaKey"\s+"([^"]+)"') |
            ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique)
        $detected = if ($branch.Count -eq 0 -or ($branch.Count -eq 1 -and $branch[0] -eq 'public')) { 'Stable' }
            elseif ($branch.Count -eq 1 -and $branch[0] -eq 'open_beta') { 'Beta' }
        if ($detected) {
            if ($Track -ne 'Auto' -and $Track -ne $detected) {
                throw "Steam reports $detected, but -Track is $Track. Use the matching installation."
            }
            $Track = $detected
        } elseif ($Track -eq 'Auto') {
            throw "Unexpected or ambiguous Steam branch ($($branch -join ', ')); specify -Track for a verified install."
        }
    }
}
if ($Track -eq 'Auto') { throw 'Could not identify the Steam branch. For a copied install, pass -Track Stable or -Track Beta.' }

$stablePath = Join-Path $release 'manifest.xml'
$betaPath = Join-Path $release 'beta/manifest.xml'
$universalPath = Join-Path $release 'universal/manifest.xml'
function Read-Version([string]$Path) {
    $versions = @(([xml](Get-Content -LiteralPath $Path -Raw)).Mod.GameVersions.Version)
    if ($versions.Count -ne 1 -or !$versions[0]) { throw "Expected one explicit version in $Path" }
    [string]$versions[0]
}
$stable = Read-Version $stablePath
$beta = Read-Version $betaPath
$branchPath = if ($Track -eq 'Stable') { $stablePath } else { $betaPath }
$previous = if ($Track -eq 'Stable') { $stable } else { $beta }
$peerVersion = if ($Track -eq 'Stable') { $beta } else { $stable }
$universal = @(([xml](Get-Content -LiteralPath $universalPath -Raw)).Mod.GameVersions.Version)
$expectedVersions = @(@($stable, $beta) | Select-Object -Unique)
if ($universal.Count -ne $expectedVersions.Count -or $stable -notin $universal -or $beta -notin $universal) {
    throw 'Universal manifest must match the Stable and Beta manifests. If you already edited a version by hand, restore the previous GameVersions entries and let -Apply update them together.'
}

$outDir = Join-Path $root ('out/refresh-' + (Get-Date -Format yyyyMMdd-HHmmss-ffff))
$target = Join-Path $release "layouts/$($game.Version)"
$helperName = 'ProbablyStolenTools.StaticLayouts.dll'
$baselineVersion = $previous
if (!(Test-Path -LiteralPath (Join-Path $release "layouts/$previous") -PathType Container)) {
    if ($previous -ne $game.Version -or $previous -eq $peerVersion) {
        throw "The previous $Track archive ($previous) is missing. Restore it or restore the previous GameVersions entries before syncing."
    }
    $baselineVersion = $peerVersion
    Write-Warning "$Track manifest already lists $previous without an archive. Using the other track ($peerVersion) as the diff baseline."
}
$prior = Get-LayoutArchive $release $baselineVersion
$alreadyArchived = Test-Path -LiteralPath $target
$existing = if ($alreadyArchived) { Get-LayoutArchive $release $game.Version } else { $null }
if ($game.Version -eq $peerVersion -and
    (!$existing -or $existing.Profile.GameAssemblyMvid -ne $game.Mvid -or
     ($existing.Profile.GameAssemblySha256 -and $existing.Profile.GameAssemblySha256 -ne $game.Sha256))) {
    throw "Both tracks declare $peerVersion but their game fingerprints differ. Do not replace the other track's archive."
}
if ($existing -and $existing.Profile.GameAssemblyMvid -ne $game.Mvid -and !$ReplaceSameVersion) {
    throw "Version $($game.Version) has a different archived game MVID. Inspect the update; rerun with -ReplaceSameVersion only to replace its profile."
}
New-Item -ItemType Directory -Path $outDir | Out-Null
$generator = Join-Path $root 'tools/StaticSnapshotLayouts'
$diffTool = Join-Path $root 'tools/LayoutDiff'
function Invoke-Dotnet([string[]]$Arguments) {
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed: $($Arguments -join ' ')" }
}
Invoke-Dotnet @('build', $generator, '-c', 'Release', '-v', 'q', '-p:UseAppHost=false') | Out-Host
$fresh = Join-Path $outDir $helperName
Invoke-Dotnet @((Join-Path $generator 'bin/Release/net8.0/StaticSnapshotLayouts.dll'), $GameDir, $fresh) | Out-Host
$now = Get-LayoutGameIdentity $GameDir
if ($now.Mvid -ne $game.Mvid -or $now.Sha256 -ne $game.Sha256 -or $now.Version -ne $game.Version) {
    throw 'Installed game changed during generation. No release files were written.'
}
$hash = (Get-FileHash -LiteralPath $fresh).Hash
Invoke-Dotnet @('build', $diffTool, '-c', 'Release', '-v', 'q', '-p:UseAppHost=false') | Out-Host
$diffFile = Join-Path $outDir 'layout-diff.json'
Invoke-Dotnet @((Join-Path $diffTool 'bin/Release/net8.0/LayoutDiff.dll'), $prior.Dll, $fresh, '--json', $diffFile) | Out-Host
$diff = Get-Content -LiteralPath $diffFile -Raw | ConvertFrom-Json
if ($diff.New.Mvid -ne $game.Mvid) { throw 'Generated layout does not match the installed game MVID.' }
$profile = [ordered]@{
    GameVersion = $game.Version
    GameAssemblyMvid = $game.Mvid
    GameAssemblySha256 = $game.Sha256
    Sha256 = $hash
    Bytes = (Get-Item -LiteralPath $fresh).Length
    Types = $diff.New.Types
    Fields = $diff.New.Fields
    Regenerable = $true
    Source = "Generated from $Track game version $($game.Version); Steam build $build."
    DoNotRegenerate = $false
}
$profile | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $outDir 'profile.json') -Encoding utf8
$report = Join-Path $outDir 'report.md'
@"
# QuickSL layout sync: $Track

- Game: $previous -> $($game.Version), Steam build $build
- Game MVID: $($game.Mvid)
- Layout SHA-256: $hash
- Other track: $peerVersion (unchanged)
- Diff baseline: $baselineVersion
- Layout delta: $($diff.Verdict). See layout-diff.json.

The generated table is a local build input. API contracts and the loader scan must pass on the assembled package before publishing it.
"@ | Set-Content -LiteralPath $report -Encoding utf8

if (!$Apply) {
    Write-Output "Preview only. Generated table and report: $outDir"
    return
}
$archiveChanged = !$existing -or $existing.Profile.Sha256 -ne $hash -or
    $existing.Profile.Types -ne $profile.Types -or $existing.Profile.Fields -ne $profile.Fields -or
    $existing.Profile.GameAssemblySha256 -ne $profile.GameAssemblySha256
if (!$archiveChanged -and $previous -eq $game.Version) {
    Write-Output "Already synchronized: $Track $($game.Version) ($($game.Mvid)). Report: $report"
    return
}
if (!$PSCmdlet.ShouldProcess("$Track $($game.Version)", 'Update local archive and tracked manifest(s)')) { return }
$manifestUpdates = @{}
if ($previous -ne $game.Version) {
    $newStable = if ($Track -eq 'Stable') { $game.Version } else { $stable }
    $newBeta = if ($Track -eq 'Beta') { $game.Version } else { $beta }
    $newVersions = @(@($newStable, $newBeta) | Select-Object -Unique)
    foreach ($manifestPath in @($branchPath, $universalPath)) {
        $text = [IO.File]::ReadAllText($manifestPath)
        $block = '<GameVersions>\s*(?:<Version>[^<]+</Version>\s*)+</GameVersions>'
        if ([regex]::Matches($text, $block).Count -ne 1) { throw "Expected one game version block in $manifestPath" }
        $eol = if ($text.Contains("`r`n")) { "`r`n" } else { "`n" }
        $versions = if ($manifestPath -eq $universalPath) { $newVersions } else { $game.Version }
        $lines = @('<GameVersions>') + @($versions | ForEach-Object { "    <Version>$_</Version>" }) + @('  </GameVersions>')
        $manifestUpdates[$manifestPath] = [regex]::Replace($text, $block, ($lines -join $eol))
    }
}
if ($archiveChanged) {
    if ($alreadyArchived) {
        Copy-Item -LiteralPath $target -Destination (Join-Path $outDir 'previous-archive') -Recurse
    }
    New-Item -ItemType Directory -Path $target -Force | Out-Null
    Copy-Item -LiteralPath $fresh -Destination (Join-Path $target $helperName) -Force
    Copy-Item -LiteralPath (Join-Path $outDir 'profile.json') -Destination (Join-Path $target 'profile.json') -Force
    $null = Get-LayoutArchive $release $game.Version
}
foreach ($manifestPath in $manifestUpdates.Keys) {
    [IO.File]::WriteAllText($manifestPath, $manifestUpdates[$manifestPath])
}
Write-Output "Synchronized $Track $($game.Version). Report: $report"
Write-Output 'No Git index, Steam installation, deployed mod, or published files were changed.'
