[CmdletBinding()]
param(
    [switch]$DryRun,
    [switch]$Plan,
    [switch]$ComparisonVersion,
    [string]$Revision = 'HEAD'
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

function Invoke-Release {
    $commit = git rev-parse --verify --end-of-options "$Revision^{commit}"
    if ($LASTEXITCODE -ne 0) { throw 'Invalid release revision.' }
    $tags = @(git tag --merged HEAD --list 'v*')
    if ($LASTEXITCODE -ne 0) { throw 'Cannot read release tags.' }
    $tag = $tags |
        Where-Object { $_ -cmatch '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$' } |
        Sort-Object { [version]$_.Substring(1) } -Descending |
        Select-Object -First 1
    if (-not $tag) {
        throw 'Expected a stable release tag on the main history.'
    }
    $baseline = $tag.Substring(1)
    if ($ComparisonVersion) { return $baseline }
    $history = @(git rev-list --first-parent "$tag..HEAD")
    if ($LASTEXITCODE -ne 0 -or ($Revision -ne 'HEAD' -and $commit -notin $history -and
            $commit -ne (git rev-parse HEAD))) { throw 'Release revision is outside the current release interval.' }
    $version = $null
    git diff --quiet $tag $commit -- src NuGet 'Directory.*' global.json eng packages
    if ($LASTEXITCODE -eq 1) {
        $kind = Get-PublicApiReleaseKind -BaselineTag $tag -Commit $commit
        $version = Get-NextVersion -CurrentVersion $baseline -ReleaseKind $kind
    }
    elseif ($LASTEXITCODE -ne 0) { throw 'Cannot determine package changes.' }

    if ($Plan) {
        return ([ordered]@{baseline = $baseline; version = $version} | ConvertTo-Json -Compress)
    }
    Write-Host "Latest release tag: $tag"
    if ($version) { Write-Host "Public API release kind: $kind"; Write-Host "Next version: $version" }
    else { Write-Host 'No unreleased package changes.' }
}

function Get-NextVersion {
    param(
        [Parameter(Mandatory)]
        [string]$CurrentVersion,

        [Parameter(Mandatory)]
        [ValidateSet('major', 'minor', 'patch')]
        [string]$ReleaseKind
    )

    $version = [version]$CurrentVersion
    if ($version.Build -lt 0) {
        throw "Version '$CurrentVersion' must have a patch component."
    }

    switch ($ReleaseKind) {
        'major' {
            return '{0}.0.0' -f ($version.Major + 1)
        }
        'minor' {
            return '{0}.{1}.0' -f $version.Major, ($version.Minor + 1)
        }
        'patch' {
            return '{0}.{1}.{2}' -f $version.Major, $version.Minor, ($version.Build + 1)
        }
    }
}

function Get-PublicApiReleaseKind {
    param(
        [Parameter(Mandatory)]
        [string]$BaselineTag, [string]$Commit
    )

    $publicApiFiles = @(
        @{
            Shipped = 'src/Incursa.OpenAI.Codex/PublicAPI.Shipped.txt'
            Unshipped = 'src/Incursa.OpenAI.Codex/PublicAPI.Unshipped.txt'
        },
        @{
            Shipped = 'src/Incursa.OpenAI.Codex.Extensions/PublicAPI.Shipped.txt'
            Unshipped = 'src/Incursa.OpenAI.Codex.Extensions/PublicAPI.Unshipped.txt'
        }
    )

    $hasMinorChange = $false
    $hasMajorChange = $false

    foreach ($filePair in $publicApiFiles) {
        $pending = Get-GitFileContents -Tag $Commit -Path $filePair.Unshipped
        if (-not [string]::IsNullOrWhiteSpace($pending)) { throw "Unshipped API entries in $($filePair.Unshipped)" }

        $currentLines = Get-NormalizedLines -Text (Get-GitFileContents -Tag $Commit -Path $filePair.Shipped)
        $previousLines = Get-NormalizedLines -Text (Get-GitFileContents -Tag $BaselineTag -Path $filePair.Shipped)

        $currentSet = New-LineSet -Lines $currentLines
        $previousSet = New-LineSet -Lines $previousLines

        $added = @()
        foreach ($line in $currentSet) {
            if (-not $previousSet.Contains($line)) {
                $added += $line
            }
        }

        $removed = @()
        foreach ($line in $previousSet) {
            if (-not $currentSet.Contains($line)) {
                $removed += $line
            }
        }

        Write-Verbose ("{0}: +{1} / -{2}" -f $filePair.Shipped, $added.Count, $removed.Count)

        if ($removed.Count -gt 0) {
            $hasMajorChange = $true
        }
        elseif ($added.Count -gt 0) {
            $hasMinorChange = $true
        }
    }

    if ($hasMajorChange) {
        return 'major'
    }

    if ($hasMinorChange) {
        return 'minor'
    }

    return 'patch'
}

function Get-GitFileContents {
    param(
        [Parameter(Mandatory)]
        [string]$Tag,

        [Parameter(Mandatory)]
        [string]$Path
    )

    $lines = & git show "${Tag}:$Path"
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to read $Path from tag $Tag."
    }

    return $lines -join [Environment]::NewLine
}

function Get-NormalizedLines {
    param(
        [Parameter(Mandatory)]
        [string]$Text
    )

    return @(
        $Text -split '\r?\n' |
            ForEach-Object { $_.TrimEnd() } |
            Where-Object { -not [string]::IsNullOrWhiteSpace($_) }
    )
}

function New-LineSet {
    param(
        [Parameter(Mandatory)]
        [string[]]$Lines
    )

    $set = [System.Collections.Generic.HashSet[string]]::new([System.StringComparer]::Ordinal)
    foreach ($line in $Lines) {
        [void]$set.Add($line)
    }

    return ,$set
}

Push-Location (Join-Path $PSScriptRoot '..')
try { Invoke-Release }
finally { Pop-Location }
