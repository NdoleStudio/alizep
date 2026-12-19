# Shared by verification and hooks; never installs or changes global toolchains.
function Invoke-CheckedNative {
    param([string] $Command, [string[]] $Arguments)
    & $Command @Arguments
    if ($LASTEXITCODE -ne 0) {
        throw "$Command $($Arguments -join ' ') failed (exit $LASTEXITCODE)."
    }
}

function Invoke-WithFoundationTools {
    param([scriptblock] $Action, [switch] $FrontendOnly)
    $repo = Split-Path $PSScriptRoot -Parent
    $names = @('PATH', 'DOTNET_ROOT', 'DOTNET_CLI_HOME', 'NUGET_PACKAGES',
        'PLAYWRIGHT_BROWSERS_PATH', 'ALIZEP_OPENAPI_OUTPUT')
    $saved = @{}
    foreach ($name in $names) {
        $saved[$name] = [Environment]::GetEnvironmentVariable($name, 'Process')
    }
    Push-Location $repo
    try {
        $nodeVersion = (Get-Content (Join-Path $repo '.node-version') -Raw).Trim()
        $privateNode = Join-Path $repo ".tools\node-v$nodeVersion-win-arm64"
        if (-not $env:CI -and $IsWindows -and (Test-Path (Join-Path $privateNode 'node.exe'))) {
            $env:PATH = "$privateNode$([IO.Path]::PathSeparator)$env:PATH"
        }
        $actualNode = & node --version
        if ($LASTEXITCODE -ne 0 -or $actualNode -ne "v$nodeVersion") {
            throw "Node $nodeVersion is required; found $actualNode."
        }
        $package = Get-Content (Join-Path $repo 'web\package.json') -Raw | ConvertFrom-Json
        $manager = $package.packageManager
        $corepack = if (-not $env:CI) { Get-Command corepack -ErrorAction SilentlyContinue }
        function Invoke-FoundationPnpm {
            param([string[]] $Arguments)
            if ($corepack) {
                Invoke-CheckedNative $corepack.Source (@($manager, '--dir', 'web') + $Arguments)
            }
            else {
                Invoke-CheckedNative 'pnpm' (@('--dir', 'web') + $Arguments)
            }
        }
        $actualPnpm = Invoke-FoundationPnpm @('--version')
        if ($actualPnpm -ne ($manager -replace '^pnpm@', '')) {
            throw "$manager is required; found $actualPnpm."
        }
        if (-not $FrontendOnly) {
            $privateDotnet = Join-Path $repo '.tools\dotnet'
            if (-not $env:CI -and (Test-Path (Join-Path $privateDotnet 'dotnet.exe'))) {
                $env:DOTNET_ROOT = $privateDotnet
                $env:PATH = "$privateDotnet$([IO.Path]::PathSeparator)$env:PATH"
                $env:DOTNET_CLI_HOME = Join-Path $repo '.tools\cli-home'
                $env:NUGET_PACKAGES = Join-Path $repo '.tools\nuget-packages'
            }
            $sdkVersion = (Get-Content (Join-Path $repo 'global.json') -Raw | ConvertFrom-Json).sdk.version
            $actualSdk = & dotnet --version
            if ($LASTEXITCODE -ne 0 -or $actualSdk -ne $sdkVersion) {
                throw ".NET SDK $sdkVersion is required; found $actualSdk."
            }
            Write-Host ".NET SDK $actualSdk"
        }
        $privateBrowsers = Join-Path $repo '.tools\playwright'
        if (-not $env:CI -and -not $env:PLAYWRIGHT_BROWSERS_PATH -and (Test-Path $privateBrowsers)) {
            $env:PLAYWRIGHT_BROWSERS_PATH = $privateBrowsers
        }
        Write-Host "Node $actualNode; pnpm $actualPnpm"
        & $Action
    }
    finally {
        Pop-Location
        foreach ($name in $names) {
            if ($null -eq $saved[$name]) {
                Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue
            }
            else {
                [Environment]::SetEnvironmentVariable($name, $saved[$name], 'Process')
            }
        }
    }
}
