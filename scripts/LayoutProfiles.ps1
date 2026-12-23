# Shared by synchronization and packaging. Game assemblies stay in the install.
function Get-LayoutGameVersion([string]$GameDir) {
    $path = Join-Path $GameDir 'Probably Stolen_Data/globalgamemanagers'
    $text = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($path))
    $text = [regex]::Replace($text, '(?<![0-9.])20[0-9]{2}\.[0-9]+\.[0-9]+[a-z][0-9]+', '')
    $versions = @([regex]::Matches($text, '(?<![0-9.])(?:[0-9]{1,2}(?:\.[0-9]{1,3}){2,3}|0\.46D)(?![0-9.])') |
        ForEach-Object Value | Sort-Object -Unique)
    if ($versions.Count -ne 1) { throw "Cannot determine the game version (found: $($versions -join ', '))." }
    $versions[0]
}

function Get-LayoutGameIdentity([string]$GameDir) {
    $assembly = Join-Path $GameDir 'Probably Stolen_Data/Managed/Assembly-CSharp.dll'
    $pe = [System.Reflection.PortableExecutable.PEReader]::new([IO.File]::OpenRead($assembly))
    try {
        $reader = [System.Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $mvid = $reader.GetGuid($reader.GetModuleDefinition().Mvid).ToString('D')
    } finally { $pe.Dispose() }
    [pscustomobject]@{
        Version = Get-LayoutGameVersion $GameDir
        Mvid = $mvid
        Sha256 = (Get-FileHash -LiteralPath $assembly).Hash
    }
}

function Get-LayoutArchive([string]$ReleaseRoot, [string]$Version) {
    if ($Version -cnotmatch '^(?:[0-9]{1,2}(?:\.[0-9]{1,3}){2,3}|0\.46D)$') {
        throw "Expected a precise safe layout version: $Version"
    }
    $folder = Join-Path $ReleaseRoot "layouts/$Version"
    $dll = Join-Path $folder 'ProbablyStolenTools.StaticLayouts.dll'
    $json = Join-Path $folder 'profile.json'
    $profile = Get-Content -LiteralPath $json -Raw -ErrorAction Stop | ConvertFrom-Json
    if ($profile.GameVersion -cne $Version -or $profile.GameAssemblyMvid -notmatch '^[0-9a-f-]{36}$' -or
        $profile.Bytes -ne (Get-Item -LiteralPath $dll -ErrorAction Stop).Length -or
        $profile.Sha256 -ne (Get-FileHash -LiteralPath $dll).Hash) {
        throw "Archived layout does not match its profile: $folder"
    }
    [pscustomobject]@{ Version = $Version; Dll = $dll; Profile = $profile }
}
