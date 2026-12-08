[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)][string]$Tag,
    [Parameter(Mandatory = $true)][string]$NotesPath,
    [string[]]$Assets = @(),
    [string]$Repository = 'MeadalFlute/ProbablyStolenTools',
    [string]$Name,
    [switch]$Prerelease
)
# Creates a GitHub release from a prepared notes file and uploads its assets.
# The token is read from GH_TOKEN so it never lands in a file, a command line or
# the shell history. Fine-grained tokens need "Contents: read and write".
$ErrorActionPreference = 'Stop'
$token = $env:GH_TOKEN
if ([string]::IsNullOrWhiteSpace($token)) {
    throw 'Set GH_TOKEN to a token with contents:write before publishing.'
}
$notesPath = (Resolve-Path -LiteralPath $NotesPath).Path
$notes = Get-Content -LiteralPath $notesPath -Raw
if (!$Name) { $Name = "QuickSL $Tag" }
$headers = @{
    Authorization          = "Bearer $token"
    Accept                 = 'application/vnd.github+json'
    'X-GitHub-Api-Version' = '2022-11-28'
}
$payload = [ordered]@{
    tag_name   = $Tag
    name       = $Name
    body       = $notes
    draft      = $false
    prerelease = [bool]$Prerelease
} | ConvertTo-Json
$release = Invoke-RestMethod -Method Post `
    -Uri "https://api.github.com/repos/$Repository/releases" `
    -Headers $headers -ContentType 'application/json' -Body $payload
Write-Output "Release=$($release.html_url)"
Write-Output "ReleaseId=$($release.id)"
foreach ($asset in $Assets) {
    $file = Get-Item -LiteralPath $asset
    $local = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
    $upload = "https://uploads.github.com/repos/$Repository/releases/$($release.id)/assets?name=$([uri]::EscapeDataString($file.Name))"
    $result = Invoke-RestMethod -Method Post -Uri $upload `
        -Headers $headers -ContentType 'application/octet-stream' -InFile $file.FullName
    # GitHub echoes a sha256 digest on upload; refuse to report success when the
    # stored bytes differ from the file that was just sent.
    if ($result.digest) {
        $remote = ($result.digest -replace '^sha256:', '').ToUpperInvariant()
        if ($remote -ne $local) { throw "Uploaded digest for $($file.Name) does not match the local file." }
        Write-Output "Asset=$($result.name) bytes=$($result.size) sha256=$local verified=digest"
    }
    else {
        Write-Output "Asset=$($result.name) bytes=$($result.size) sha256=$local verified=none"
    }
}
