#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
. (Join-Path $PSScriptRoot 'foundation-tools.ps1')

Invoke-WithFoundationTools {
    foreach ($name in @('NEXT_PUBLIC_API_URL', 'NEXT_PUBLIC_CLERK_PUBLISHABLE_KEY')) {
        if ([string]::IsNullOrWhiteSpace([Environment]::GetEnvironmentVariable($name))) {
            throw "Set $name explicitly before verification; see web\README.md for offline build values."
        }
    }
    $schema = Join-Path 'api' 'Api' 'openapi.json'
    $env:ALIZEP_OPENAPI_OUTPUT = Join-Path (Get-Location) $schema
    $solution = Join-Path 'api' 'Api.slnx'
    $testProject = Join-Path 'api' 'Api.Tests' 'Api.Tests.csproj'
    Write-Host '== Contract-drift regression (isolated Git fixture) =='
    Invoke-CheckedNative 'pwsh' @('-NoProfile', '-File', (Join-Path $PSScriptRoot 'test-contract-drift.ps1'))
    Write-Host '== Locked backend restore, Release build and all MTP tests =='
    Invoke-CheckedNative 'dotnet' @('restore', $solution, '--locked-mode')
    Invoke-CheckedNative 'dotnet' @('build', $solution, '-c', 'Release', '--no-restore')
    Invoke-CheckedNative 'dotnet' @('test', '--solution', $solution, '-c', 'Release', '--no-build', '--no-restore')

    Write-Host '== Frozen frontend install and deterministic contract generation =='
    Invoke-FoundationPnpm @('install', '--frozen-lockfile')
    Invoke-FoundationPnpm @('run', 'api:generate')
    $contract = @($schema, (Join-Path 'web' 'lib\generated\api.ts'))
    $first = @($contract | ForEach-Object { (Get-FileHash $_ -Algorithm SHA256).Hash })
    Invoke-CheckedNative 'dotnet' @('test', '--project', $testProject,
        '-c', 'Release', '--no-build', '--no-restore', '--', '--filter-class', '*OpenApiTests')
    Invoke-FoundationPnpm @('run', 'api:generate')
    $second = @($contract | ForEach-Object { (Get-FileHash $_ -Algorithm SHA256).Hash })
    if (Compare-Object $first $second -SyncWindow 0) {
        throw 'Schema/client regeneration is not byte-for-byte deterministic.'
    }
    & (Join-Path $PSScriptRoot 'check-contract-drift.ps1')

    foreach ($script in @('lint', 'typecheck', 'test', 'format:check', 'build')) {
        Write-Host "== Frontend $script =="
        Invoke-FoundationPnpm @('run', $script)
    }
    Write-Host '== Default offline Playwright (static export and mocked UI; NOT live Clerk) =='
    Push-Location web
    try {
        & node --input-type=module -e "import { chromium } from '@playwright/test'; const browser = await chromium.launch(); await browser.close();"
        $browserMissing = $LASTEXITCODE -ne 0
    }
    finally { Pop-Location }
    if ($browserMissing) {
        Write-Host 'Pinned headless Chromium could not launch; installing browser prerequisites.'
        $install = @('exec', 'playwright', 'install')
        if ($IsLinux) { $install += '--with-deps' }
        Invoke-FoundationPnpm ($install + 'chromium')
    }
    Invoke-FoundationPnpm @('run', 'test:e2e')
    Write-Host 'Foundation offline checks passed. Live Clerk acceptance remains a separate approved run.'
}
