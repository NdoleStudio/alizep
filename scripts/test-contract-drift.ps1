#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'foundation-tools.ps1')

$repo = Split-Path $PSScriptRoot -Parent
$fixture = Join-Path $repo 'artifacts\task-9-contract-drift-fixture'
$checker = Join-Path $PSScriptRoot 'check-contract-drift.ps1'
if (Test-Path -LiteralPath $fixture) {
    throw "Refusing to reuse or remove an existing fixture: $fixture"
}
$gitVariables = @('GIT_DIR', 'GIT_COMMON_DIR', 'GIT_WORK_TREE', 'GIT_INDEX_FILE',
    'GIT_OBJECT_DIRECTORY', 'GIT_ALTERNATE_OBJECT_DIRECTORIES')
$saved = @{}
foreach ($name in $gitVariables) {
    $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
}
$created = $false
$entered = $false
try {
    New-Item -ItemType Directory -Path $fixture | Out-Null
    $created = $true
    Push-Location $fixture
    $entered = $true
    Invoke-CheckedNative 'git' @('init', '--quiet')
    Invoke-CheckedNative 'git' @('config', 'core.autocrlf', 'false')
    New-Item -ItemType Directory -Path 'empty-hooks', 'api\Api', 'web\lib\generated' | Out-Null
    Invoke-CheckedNative 'git' @('config', 'core.hooksPath', (Join-Path $fixture 'empty-hooks'))
    $contract = @((Join-Path 'api' 'Api' 'openapi.json'), (Join-Path 'web' 'lib\generated\api.ts'))
    foreach ($path in $contract) { Set-Content -LiteralPath $path -Value 'baseline' -Encoding utf8NoBOM }
    Invoke-CheckedNative 'git' (@('add', '--') + $contract)
    Invoke-CheckedNative 'git' @('-c', 'user.name=Foundation regression',
        '-c', 'user.email=foundation@example.invalid', '-c', 'commit.gpgsign=false',
        'commit', '--quiet', '-m', 'test: seed isolated contract fixture')

    $failures = [Collections.Generic.List[string]]::new()
    $cases = @(@{ Name = 'clean'; Path = $null; Kind = 'clean' })
    foreach ($path in $contract) {
        foreach ($kind in @('unstaged', 'staged-and-worktree', 'index-only')) {
            $cases += @{ Name = "$path / $kind"; Path = $path; Kind = $kind }
        }
    }
    foreach ($case in $cases) {
        foreach ($path in $contract) { Set-Content -LiteralPath $path -Value 'baseline' -Encoding utf8NoBOM }
        Invoke-CheckedNative 'git' (@('add', '--') + $contract)
        if ($case.Kind -ne 'clean') {
            Set-Content -LiteralPath $case.Path -Value 'incorrect generated contract' -Encoding utf8NoBOM
            if ($case.Kind -ne 'unstaged') {
                Invoke-CheckedNative 'git' @('add', '--', $case.Path)
            }
            if ($case.Kind -eq 'index-only') {
                # Model regeneration restoring HEAD's bytes without touching the staged blob.
                Set-Content -LiteralPath $case.Path -Value 'baseline' -Encoding utf8NoBOM
            }
        }
        & git diff --quiet HEAD -- @contract
        $worktreeDiff = $LASTEXITCODE
        & git diff --cached --quiet HEAD -- @contract
        $indexDiff = $LASTEXITCODE
        $expectedWorktree = if ($case.Kind -in @('clean', 'index-only')) { 0 } else { 1 }
        $expectedIndex = if ($case.Kind -in @('clean', 'unstaged')) { 0 } else { 1 }
        if ($worktreeDiff -ne $expectedWorktree -or $indexDiff -ne $expectedIndex) {
            throw "Invalid fixture precondition: $($case.Name)"
        }
        $indexBefore = (Get-FileHash '.git\index' -Algorithm SHA256).Hash
        $exit = 0
        try {
            & $checker | Out-Null
        }
        catch {
            # Inspect the exception itself, not terminal-wrapped, colourised stderr.
            if ($_.Exception.Message -notmatch '^git diff .* failed \(exit 1\)\.$') {
                throw
            }
            $exit = $LASTEXITCODE
        }
        $indexAfter = (Get-FileHash '.git\index' -Algorithm SHA256).Hash
        if ($indexBefore -ne $indexAfter) {
            throw "Checker changed the fixture index: $($case.Name)"
        }
        $expectedExit = if ($case.Kind -eq 'clean') { 0 } else { 1 }
        if ($exit -ne $expectedExit) {
            $failures.Add("$($case.Name): expected exit $expectedExit, actual $exit")
        }
        Write-Host "$($case.Name): worktree=$worktreeDiff index=$indexDiff checker=$exit expected=$expectedExit; index SHA-256 unchanged"
    }
    if ($failures.Count) { throw ($failures -join "`n") }
    Write-Host 'All 7 contract-drift cases passed; every checker invocation preserved the index.'
}
finally {
    if ($entered) { Pop-Location }
    if ($created) { Remove-Item -LiteralPath $fixture -Recurse -Force }
    foreach ($name in $gitVariables) {
        if ($null -eq $saved[$name]) {
            Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
        }
        else {
            [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process')
        }
    }
}
