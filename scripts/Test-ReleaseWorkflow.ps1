$python = if ($IsWindows) { 'python' } else { 'python3' }
& $python -I -B (Join-Path $PSScriptRoot 'test-release-scope.py')
if ($LASTEXITCODE -ne 0) { throw 'Release scope validation failed.' }
& $python -I -B (Join-Path $PSScriptRoot 'test-automatic-release.py')
if ($LASTEXITCODE -ne 0) { throw 'Release workflow validation failed.' }
