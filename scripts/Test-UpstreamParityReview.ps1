[CmdletBinding()]
param()

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$root = [System.IO.Directory]::CreateTempSubdirectory('parity-fixture-').FullName
$previousOutput = $env:GITHUB_OUTPUT
$previousUpstream = $env:CODEX_UPSTREAM_REPO_PATH
try {
    $repo = Join-Path $root 'incursa' 'fixture sdk'
    $upstream = Join-Path $root 'openai' 'codex'
    $quality = Join-Path $repo 'quality'
    $scriptPath = Join-Path $repo 'scripts' 'Invoke-UpstreamParityReview.ps1'
    $report = Join-Path $quality 'upstream-parity-gaps.md'
    $output = Join-Path $root 'fixture-output.txt'
    $env:GITHUB_OUTPUT = $output
    $env:CODEX_UPSTREAM_REPO_PATH = $null
    [void][System.IO.Directory]::CreateDirectory($quality)
    [void][System.IO.Directory]::CreateDirectory((Split-Path -Parent $scriptPath))
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Invoke-UpstreamParityReview.ps1') -Destination $scriptPath

    # Construct only disposable history. No checkout, signing key or network access is needed.
    git init --quiet --initial-branch=main $upstream
    if ($LASTEXITCODE) { throw 'Could not initialize the fixture repository.' }
    @'
commit refs/heads/main
committer Fixture <fixture@example.invalid> 1700000000 +0000
data 4
base
M 100644 inline sdk/python/example.py
data 1
a

commit refs/heads/main
committer Fixture <fixture@example.invalid> 1700000001 +0000
data 6
update
M 100644 inline sdk/python/example.py
data 1
b

done

'@ -replace "`r`n", "`n" | git -C $upstream fast-import --quiet
    if ($LASTEXITCODE) { throw 'Could not import fixture history.' }
    $base = git -C $upstream rev-parse 'HEAD~1'
    $head = git -C $upstream rev-parse HEAD
    $state = @{
        upstreams = @{
            python = @{ trackedPath = 'sdk/python'; lastReviewedCommit = $base }
            typescript = @{ trackedPath = 'sdk/typescript'; lastReviewedCommit = $base }
        }
    }
    $statePath = Join-Path $quality 'upstream-parity.json'
    $state | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath
    & $scriptPath -UpstreamRepoPath $upstream
    if (Test-Path -LiteralPath $report) { throw 'Read-only review wrote a report.' }
    & $scriptPath -UpstreamRepoPath $upstream -WriteReport
    $text = Get-Content -LiteralPath $report -Raw
    $outputs = Get-Content -LiteralPath $output
    if (-not $text.Contains('sdk/python/example.py') -or -not $text.Contains('Commit count: 1') -or
        -not $text.Contains('Commit count: 0') -or $outputs -notcontains 'status=updates-found' -or
        $outputs -notcontains "upstream_head=$head" -or $outputs -notcontains "report_path=$report") {
        throw 'Review did not report the tracked change and expected output paths.'
    }

    $state.upstreams.python.lastReviewedCommit = $head
    $state | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $statePath
    $customReport = Join-Path $root 'another location' 'review.md'
    & $scriptPath -WriteReport -ReportPath $customReport
    if ((Get-Content -LiteralPath $customReport -Raw) -notmatch 'Status: current' -or
        (Get-Content -LiteralPath $output) -notcontains 'status=current') {
        throw 'Sibling checkout or custom report directory failed.'
    }
    if (Get-ChildItem -LiteralPath $root -Recurse -Force | Where-Object { $_.Name.Contains('\') }) {
        throw 'A path component contains a literal backslash.'
    }
}
finally {
    $env:GITHUB_OUTPUT = $previousOutput
    $env:CODEX_UPSTREAM_REPO_PATH = $previousUpstream
    Remove-Item -LiteralPath $root -Recurse -Force
}
