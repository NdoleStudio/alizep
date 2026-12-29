#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$web = Join-Path $PSScriptRoot '..\web'
$image = "alizep-web-check:$([guid]::NewGuid().ToString('N'))"
docker build --quiet --tag $image $web
if ($LASTEXITCODE) { throw 'Could not build the static demo image.' }
$container = $null
try {
    $container = docker run --rm -d -p 127.0.0.1::80 $image
    if ($LASTEXITCODE) { throw 'Could not start the static demo image.' }
    $origin = 'http://' + (docker port $container 80/tcp)
    if ($LASTEXITCODE) { throw 'Could not discover the published demo port.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(20)
    do {
        try {
            Invoke-WebRequest "$origin/" -TimeoutSec 2 | Out-Null
            break
        } catch {
            if ([DateTime]::UtcNow -ge $deadline) { throw }
            Start-Sleep -Milliseconds 250
        }
    } while ($true)
    foreach ($route in 'dashboard', 'onboarding', 'settings') {
        $response = Invoke-WebRequest "$origin/${route}?probe=1" -MaximumRedirection 2
        if ($response.BaseResponse.RequestMessage.RequestUri.AbsoluteUri -ne "$origin/${route}/?probe=1") {
            throw "The $route redirect lost the published origin or query string."
        }
    }
} finally {
    if ($container) { docker stop $container | Out-Null }
    docker image rm $image | Out-Null
}
