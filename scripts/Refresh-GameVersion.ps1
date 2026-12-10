[CmdletBinding()]
param(
    [string]$GameDir,
    [string]$GameVersion,
    [string]$Version,
    [switch]$SkipTests,
    [switch]$NoDeploy,
    [switch]$NoPackage,
    [switch]$DryRun
)
# Refreshes the shipped static layout for whatever beta build is installed, then
# takes the release all the way to a deployed install. It never pushes, tags or
# publishes: those stay manual on purpose.
#
# The whole point is that the compliant path has no runtime escape hatch. The
# table has to be generated at build time and shipped as literal type and field
# tokens, because Reflection.Emit and runtime name lookups are both refused by
# the scanner since 2026-12-10. So this script automates the rebuild, not the
# mod.
$ErrorActionPreference = 'Stop'
$root = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$layouts = Join-Path $root 'release\layouts'
$stable = '0.46D'
# The local SDK cannot launch apphost executables (dotnet run exits 5 silently),
# so every nested build has to go through dotnet <dll>.
$env:UseAppHost = 'false'

function Write-Step([string]$Text) { Write-Output "==> $Text" }

function Invoke-Git([string[]]$Arguments) {
    $output = & git -C $root @Arguments 2>&1
    if ($LASTEXITCODE -ne 0) { throw "git $($Arguments -join ' ') failed: $output" }
    return $output
}

function Get-AssemblyMvid([string]$Path) {
    $stream = [IO.File]::OpenRead($Path)
    $pe = $null
    try {
        $pe = [System.Reflection.PortableExecutable.PEReader]::new($stream)
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        return $reader.GetGuid($reader.GetModuleDefinition().Mvid).ToString()
    }
    finally {
        if ($pe) { $pe.Dispose() } else { $stream.Dispose() }
    }
}

# Application.version lives in PlayerSettings inside globalgamemanagers. There is
# no text file to read, so the version is the one dotted number that is not part
# of the Unity engine version. Anything ambiguous is refused rather than guessed.
function Get-GameVersion([string]$Directory) {
    $path = Join-Path $Directory 'Probably Stolen_Data\globalgamemanagers'
    if (!(Test-Path -LiteralPath $path)) { throw "globalgamemanagers not found under $Directory." }
    $text = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($path))
    $unity = @([regex]::Matches($text, '20[0-9]{2}\.[0-9]+\.[0-9]+[a-z][0-9]+') | ForEach-Object { $_.Value })
    $found = [System.Collections.Generic.List[string]]::new()
    foreach ($match in [regex]::Matches($text, '(?<![0-9.])([0-9]{1,2}\.[0-9]{1,2}\.[0-9]{1,2}(?:\.[0-9]{1,3})?)(?![0-9])')) {
        $candidate = $match.Groups[1].Value
        if ($found.Contains($candidate)) { continue }
        $insideUnity = $false
        foreach ($engine in $unity) { if ($engine.Contains($candidate)) { $insideUnity = $true; break } }
        if (!$insideUnity) { $found.Add($candidate) }
    }
    if ($found.Count -ne 1) {
        throw "Cannot identify the game version from globalgamemanagers (candidates: $($found -join ', ')). Pass -GameVersion."
    }
    return $found[0]
}

function Read-TextPreservingBom([string]$Path) {
    $bytes = [IO.File]::ReadAllBytes($Path)
    $bom = $bytes.Length -ge 3 -and $bytes[0] -eq 0xEF -and $bytes[1] -eq 0xBB -and $bytes[2] -eq 0xBF
    return @{ Text = [IO.File]::ReadAllText($Path); Bom = $bom }
}

# Every rewrite states how many matches it expects, so a refactor that changes
# the wording stops the run instead of silently shipping half-updated text.
function Set-Exact([string]$RelativePath, [string]$Pattern, [string]$Replacement, [int]$Expected = 1) {
    $path = Join-Path $root $RelativePath
    $file = Read-TextPreservingBom $path
    $count = ([regex]::Matches($file.Text, $Pattern)).Count
    if ($count -ne $Expected) {
        throw "$RelativePath : expected $Expected match(es) for '$Pattern', found $count."
    }
    [IO.File]::WriteAllText($path, [regex]::Replace($file.Text, $Pattern, $Replacement), (New-Object Text.UTF8Encoding($file.Bom)))
}

function Get-ArchivedVersions {
    if (!(Test-Path -LiteralPath $layouts)) { return @() }
    return @(Get-ChildItem -LiteralPath $layouts -Directory | ForEach-Object { $_.Name } |
        Sort-Object { [version]($_ -replace '[^0-9.]', '') } -Descending)
}

function Step-Minor([string]$Text) {
    $parts = $Text.Split('.')
    $parts[$parts.Length - 1] = ([int]$parts[$parts.Length - 1] + 1).ToString()
    return ($parts -join '.')
}

# ---------------------------------------------------------------- preconditions
Write-Step 'checking the working tree'
$status = @(& git -C $root status --porcelain)
if ($LASTEXITCODE -ne 0) { throw 'git status failed.' }
if ($status.Count -gt 0) {
    throw "Commit or stash the working tree first; packaging refuses a dirty source tree.`n$($status -join "`n")"
}

if (!$GameDir) {
    $props = Join-Path $root 'src\ProbablyStolenTools\local.props'
    if (Test-Path -LiteralPath $props) {
        [xml]$definition = Get-Content -LiteralPath $props -Raw
        $GameDir = $definition.Project.PropertyGroup.GameDir
    }
}
if (!$GameDir) { throw 'Pass -GameDir; local.props has no GameDir.' }
$GameDir = (Resolve-Path -LiteralPath $GameDir).Path

$assembly = Join-Path $GameDir 'Probably Stolen_Data\Managed\Assembly-CSharp.dll'
if (!(Test-Path -LiteralPath $assembly)) { throw "Assembly-CSharp.dll not found under $GameDir." }
$mvid = Get-AssemblyMvid $assembly
$assemblyHash = (Get-FileHash -LiteralPath $assembly -Algorithm SHA256).Hash
if (!$GameVersion) { $GameVersion = Get-GameVersion $GameDir }
Write-Step "game $GameVersion mvid=$mvid"

$currentVersion = (Select-String -LiteralPath (Join-Path $root 'src\ProbablyStolenTools\Plugin.cs') -Pattern 'Version = "([^"]+)"').Matches[0].Groups[1].Value
if (!$Version) { $Version = Step-Minor $currentVersion }
Write-Step "mod $currentVersion -> $Version"

# ------------------------------------------------------------------- idempotence
$target = Join-Path $layouts $GameVersion
$profilePath = Join-Path $target 'profile.json'
if (Test-Path -LiteralPath $profilePath) {
    $archived = Get-Content -LiteralPath $profilePath -Raw | ConvertFrom-Json
    if ($archived.GameAssemblyMvid -ne $mvid) {
        throw "$GameVersion is already archived with mvid $($archived.GameAssemblyMvid) but the installed build is $mvid. Bump -GameVersion or remove the stale archive."
    }
    Write-Output "Nothing to do: $GameVersion ($mvid) is already archived and shipped."
    Write-Output "Archived table: $(Join-Path $target 'ProbablyStolenTools.StaticLayouts.dll')"
    exit 0
}

$previousVersions = @(Get-ArchivedVersions | Where-Object { $_ -ne $GameVersion })
if ($previousVersions.Count -eq 0) { throw 'No previous archive to diff against; archive the current build first.' }
$previousVersion = $previousVersions[0]
$previousTable = Join-Path $layouts "$previousVersion\ProbablyStolenTools.StaticLayouts.dll"
Write-Step "diffing against $previousVersion"

# --------------------------------------------------------------------- generate
Write-Step 'building the layout generator'
& dotnet build (Join-Path $root 'tools\StaticSnapshotLayouts\StaticSnapshotLayouts.csproj') -c Release -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'The layout generator did not build.' }
$generator = Join-Path $root 'tools\StaticSnapshotLayouts\bin\Release\net8.0\StaticSnapshotLayouts.dll'

New-Item -ItemType Directory -Force -Path $target | Out-Null
$tablePath = Join-Path $target 'ProbablyStolenTools.StaticLayouts.dll'
Write-Step "generating $GameVersion"
$generated = & dotnet $generator $GameDir $tablePath 2>&1
if ($LASTEXITCODE -ne 0) { throw "Layout generation failed: $generated" }
Write-Output ($generated | Where-Object { $_ -match 'Static layouts generated|Assembly-CSharp' })
$generatedMvid = ($generated | Select-String -Pattern 'Assembly-CSharp\.dll mvid=([0-9a-f-]+)').Matches[0].Groups[1].Value
if ($generatedMvid -ne $mvid) { throw "Generated table targets $generatedMvid but the game assembly is $mvid." }
$tableHash = (Get-FileHash -LiteralPath $tablePath -Algorithm SHA256).Hash
$tableBytes = (Get-Item -LiteralPath $tablePath).Length

# ------------------------------------------------------------------------- diff
Write-Step 'classifying the delta'
& dotnet build (Join-Path $root 'tools\LayoutDiff\LayoutDiff.csproj') -c Release -v q --nologo | Out-Null
if ($LASTEXITCODE -ne 0) { throw 'LayoutDiff did not build.' }
$diffTool = Join-Path $root 'tools\LayoutDiff\bin\Release\net8.0\LayoutDiff.dll'
$reportDir = Join-Path $root ('out\refresh-' + (Get-Date -Format 'yyyyMMdd-HHmmss'))
New-Item -ItemType Directory -Force -Path $reportDir | Out-Null
$diffJson = Join-Path $reportDir 'layout-diff.json'
$diffText = & dotnet $diffTool $previousTable $tablePath --json $diffJson 2>&1
if ($LASTEXITCODE -ne 0) { throw "LayoutDiff failed: $diffText" }
Write-Output $diffText
$diff = Get-Content -LiteralPath $diffJson -Raw | ConvertFrom-Json

$profile = [ordered]@{
    GameVersion       = $GameVersion
    GameAssemblyMvid  = $mvid
    GameAssemblySha256 = $assemblyHash
    Sha256            = $tableHash
    Bytes             = $tableBytes
    Regenerable       = $true
    Source            = "Generated on $(Get-Date -Format 'yyyy-MM-dd') from the installed build. Archived so this release can still be rebuilt after the game moves on."
    DoNotRegenerate   = $false
}
$profile | ConvertTo-Json | Set-Content -LiteralPath $profilePath -Encoding utf8

# ----------------------------------------------------------------------- report
$business = $diff.BusinessChanges
$lines = [System.Collections.Generic.List[string]]::new()
$lines.Add("# QuickSL $Version : beta $GameVersion 静态表刷新")
$lines.Add('')
$lines.Add("生成时间 $(Get-Date -Format 'yyyy-MM-dd HH:mm')，对比基线 $previousVersion。")
$lines.Add('')
$lines.Add('| | 旧 | 新 |')
$lines.Add('| --- | --- | --- |')
$lines.Add("| 游戏版本 | $previousVersion | $GameVersion |")
$lines.Add("| MVID | $($diff.Old.Mvid) | $($diff.New.Mvid) |")
$lines.Add("| 类型 | $($diff.Old.Types) | $($diff.New.Types) |")
$lines.Add("| 字段 | $($diff.Old.Fields) | $($diff.New.Fields) |")
$lines.Add('')
$lines.Add("## 判定：$($diff.Verdict)")
$lines.Add('')
$lines.Add($(if ($diff.Verdict -eq 'Inert') {
    '差异只涉及编译器生成的闭包类，快照能触及的类型没有改变形状。'
} else {
    '有非编译器类型改变了形状，需要确认新字段是否属于应被回溯的状态。'
}))
$lines.Add('')
if (@($business.Added).Count -eq 0 -and @($business.Removed).Count -eq 0 -and @($business.Changed).Count -eq 0) {
    $lines.Add('业务类型没有变化，差异全部是编译器生成的闭包类重新编号。')
}
else {
    $lines.Add('### 新增类型')
    foreach ($name in $business.Added) { $lines.Add("- ``$name``") }
    $lines.Add('')
    $lines.Add('### 删除类型')
    foreach ($name in $business.Removed) { $lines.Add("- ``$name``") }
    $lines.Add('')
    $lines.Add('### 字段变化')
    foreach ($change in $business.Changed) {
        $plus = if (@($change.AddedFields).Count -gt 0) { '+ ' + ($change.AddedFields -join ', ') } else { '' }
        $minus = if (@($change.RemovedFields).Count -gt 0) { '- ' + ($change.RemovedFields -join ', ') } else { '' }
        $lines.Add("- ``$($change.Type)`` $plus $minus")
    }
    $lines.Add('')
    $lines.Add('逐条确认新字段是否属于应被回溯的状态；字段类型仍由运行时严格校验，改型会显式拒绝。')
}
$lines.Add('')
$lines.Add('## 产物')
$lines.Add('')
$lines.Add("| 文件 | 字节 | SHA-256 |")
$lines.Add('| --- | --- | --- |')
$lines.Add("| 单表 | $tableBytes | ``$tableHash`` |")
$lines.Add('')
$reportPath = Join-Path $reportDir 'report.md'
$lines | Set-Content -LiteralPath $reportPath -Encoding utf8
Write-Step "report $reportPath"

if ($DryRun) {
    Write-Output 'DryRun: stopping before any source change.'
    exit 0
}

# ------------------------------------------------------------- version rewrites
Write-Step 'rewriting versions'
$nextGame = Step-Minor $GameVersion
Set-Exact 'src\ProbablyStolenTools\Plugin.cs' 'Version = "[^"]+"' "Version = `"$Version`""
foreach ($manifest in 'release\manifest.xml', 'release\beta\manifest.xml', 'release\universal\manifest.xml') {
    Set-Exact $manifest '<ModVersion>[^<]+</ModVersion>' "<ModVersion>$Version</ModVersion>"
}
Set-Exact 'release\beta\manifest.xml' "<Version>$previousVersion</Version>" "<Version>$GameVersion</Version>"
Set-Exact 'release\universal\manifest.xml' "<Version>$previousVersion</Version>" "<Version>$GameVersion</Version>"
Set-Exact 'src\ProbablyStolenTools\UpdateNoticeSchedule.cs' 'Beta 支持到 [0-9]+(?:\.[0-9]+)+' "Beta 支持到 $GameVersion"
Set-Exact 'src\ProbablyStolenTools\UpdateNoticeSchedule.cs' 'Beta support now covers [0-9]+(?:\.[0-9]+)+' "Beta support now covers $GameVersion"
Set-Exact 'src\ProbablyStolenTools\UpdateNoticeSchedule.cs' 'Revision = ":[^"]+"' "Revision = `":$(Get-Date -Format 'yyyyMMdd')-beta-1`""
Set-Exact 'tests\CheckpointTests\UpdateNoticeTests.cs' 'Contains\("[0-9]+(?:\.[0-9]+)+"\)' "Contains(`"$GameVersion`")"
Set-Exact 'tests\ReleaseCompatibility\Program.cs' 'v != "[0-9]+(?:\.[0-9]+)+"' "v != `"$GameVersion`""
Set-Exact 'tests\ReleaseCompatibility\Program.cs' 'precise [0-9]+(?:\.[0-9]+)+ excludes [0-9]+(?:\.[0-9]+)+' "precise $GameVersion excludes $nextGame"
# The four rows are one block: the first keeps its original indentation and the
# rest are joined back with the same eight spaces.
$rows = @(
    "(`"$GameVersion`", `"$GameVersion`", `"Yes`"),",
    "(`"1.0.1`", `"$GameVersion`", `"Yes`"),",
    "(`"$GameVersion`", `"$nextGame`", `"No`"),",
    "(`"1.0.1`", `"$nextGame`", `"Yes`"),"
) -join "`n        "
Set-Exact 'tests\ReleaseCompatibility\Program.cs' '(?s)\("[0-9]+(?:\.[0-9]+)+", "[0-9]+(?:\.[0-9]+)+", "Yes"\),\s*\("1\.0\.1", "[0-9]+(?:\.[0-9]+)+", "Yes"\),\s*\("[0-9]+(?:\.[0-9]+)+", "[0-9]+(?:\.[0-9]+)+", "No"\),\s*\("1\.0\.1", "[0-9]+(?:\.[0-9]+)+", "Yes"\),' $rows
Set-Exact 'docs\workshop\update_notes_since_1.0.5.bbcode' 'Beta 支持到 \[b\][0-9]+(?:\.[0-9]+)+\[/b\]' "Beta 支持到 [b]$GameVersion[/b]"
Set-Exact 'docs\workshop\update_notes_since_1.0.5_en.bbcode' 'Beta support now covers \[b\][0-9]+(?:\.[0-9]+)+\[/b\]' "Beta support now covers [b]$GameVersion[/b]"

$oldNotes = Join-Path $root "docs\release-notes-$currentVersion.md"
if (Test-Path -LiteralPath $oldNotes) {
    $newNotes = Join-Path $root "docs\release-notes-$Version.md"
    Invoke-Git @('mv', "docs/release-notes-$currentVersion.md", "docs/release-notes-$Version.md") | Out-Null
    Set-Exact "docs\release-notes-$Version.md" '# QuickSL [0-9]+(?:\.[0-9]+)+' "# QuickSL $Version"
    Set-Exact "docs\release-notes-$Version.md" 'Beta 支持到 \*\*[0-9]+(?:\.[0-9]+)+\*\*' "Beta 支持到 **$GameVersion**"
    Set-Exact "docs\release-notes-$Version.md" 'Beta support now covers \*\*[0-9]+(?:\.[0-9]+)+\*\*' "Beta support now covers **$GameVersion**"
}

# ------------------------------------------------------------------------ tests
if (!$SkipTests) {
    Write-Step 'running CheckpointTests'
    & dotnet build (Join-Path $root 'tests\CheckpointTests\CheckpointTests.csproj') -c Release -v q --nologo | Out-Null
    if ($LASTEXITCODE -ne 0) { throw 'CheckpointTests did not build.' }
    $testOutput = & dotnet (Join-Path $root 'tests\CheckpointTests\bin\Release\net6.0\CheckpointTests.dll') 2>&1
    if ($LASTEXITCODE -ne 0) { throw "CheckpointTests failed: $($testOutput | Select-Object -Last 5)" }
    Write-Output ($testOutput | Select-Object -Last 1)
}

# ----------------------------------------------------------------------- commit
Write-Step 'committing the refresh'
Invoke-Git @('add', '-A') | Out-Null
$message = @"
feat: refresh the static layout for beta $GameVersion as $Version

The installed build reports $GameVersion and its Assembly-CSharp MVID is $mvid,
so the shipped table no longer matches and checkpoints were refused.

Verdict from tools/LayoutDiff: $($diff.Verdict). $($diff.Reason)

The $stable profile is untouched and still comes from release/layouts/$stable.
"@
Invoke-Git @('commit', '-q', '-m', $message) | Out-Null
$commit = (Invoke-Git @('rev-parse', 'HEAD')).Trim()
Write-Output "commit $commit"

# ---------------------------------------------------------------------- package
if ($NoPackage) {
    Write-Output ''
    Write-Output "version  $Version (game $GameVersion)"
    Write-Output "commit   $commit"
    Write-Output "report   $reportPath"
    Write-Output 'Stopped before packaging: -NoPackage.'
    exit 0
}

Write-Step 'packaging'
$packageRoot = Join-Path $root "out\quicksl-$Version-universal"
if (Test-Path -LiteralPath $packageRoot) { throw "$packageRoot already exists; remove it first." }
& (Join-Path $root 'scripts\Package-FullRelease.ps1') `
    -GameDir $GameDir `
    -ManifestPath (Join-Path $root 'release\universal\manifest.xml') `
    -OutputRoot $packageRoot `
    -AdditionalLayoutPaths (Join-Path $layouts "$stable\ProbablyStolenTools.StaticLayouts.dll") |
    Select-Object -Last 3

# ----------------------------------------------------------------------- deploy
if (!$NoDeploy) {
    Write-Step 'deploying'
    & (Join-Path $root 'scripts\Deploy-FullRelease.ps1') `
        -GameDir $GameDir `
        -PackageDirectory (Join-Path $packageRoot 'ProbablyStolenTools') |
        Select-Object -Last 7
}

$provenance = Get-Content -LiteralPath (Join-Path $packageRoot 'provenance.json') -Raw | ConvertFrom-Json
Write-Output ''
Write-Output "version  $Version"
Write-Output "package  $packageRoot"
Write-Output "zip      $($provenance.ZipBytes) bytes / $($provenance.ZipSHA256)"
Write-Output "commit   $commit"
Write-Output "report   $reportPath"
Write-Output 'Not pushed, tagged or published: that stays manual.'
