#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'foundation-tools.ps1')

$contract = @((Join-Path 'api' 'Api' 'openapi.json'), (Join-Path 'web' 'lib\generated\api.ts'))
Invoke-CheckedNative 'git' (@('diff', '--exit-code', 'HEAD', '--') + $contract)
# Regeneration can restore the worktree while an incorrect staged blob survives.
Invoke-CheckedNative 'git' (@('diff', '--cached', '--exit-code', 'HEAD', '--') + $contract)
