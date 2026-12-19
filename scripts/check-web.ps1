#Requires -Version 7.0
param([Parameter(Mandatory)][ValidateSet('lint', 'format:check')][string] $Check)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'foundation-tools.ps1')
Invoke-WithFoundationTools -FrontendOnly {
    Invoke-FoundationPnpm @('run', $Check)
}
