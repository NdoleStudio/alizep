#Requires -Version 7.0
$ErrorActionPreference = 'Stop'
$api = Join-Path $PSScriptRoot '..\api\Api'
$image = "alizep-api-check:$([guid]::NewGuid().ToString('N'))"
docker build --quiet --tag $image $api
if ($LASTEXITCODE) { throw 'Could not build the API image.' }
$container = $null
try {
    $container = docker run -d -p 127.0.0.1::8080 `
        -e ASPNETCORE_ENVIRONMENT=Production `
        -e Clerk__Issuer=https://clerk.alizep.test `
        -e Clerk__AuthorizedParties__0=https://app.alizep.test `
        -e Clerk__BackendSecret=offline-placeholder `
        -e Clerk__WebhookSecret=offline-placeholder `
        -e Cors__Origins__0=https://app.alizep.test `
        $image
    if ($LASTEXITCODE) { throw 'Could not start the API image.' }
    $origin = 'http://' + (docker port $container 8080/tcp)
    if ($LASTEXITCODE) { throw 'Could not discover the mapped API port.' }
    $deadline = [DateTime]::UtcNow.AddSeconds(30)
    do {
        try {
            $live = Invoke-WebRequest "$origin/health/live" -TimeoutSec 3 -SkipHttpErrorCheck
            break
        } catch {
            if ([DateTime]::UtcNow -ge $deadline) { throw }
            Start-Sleep -Milliseconds 250
        }
    } while ($true)
    if ($live.StatusCode -ne 200 -or ($live.Content | ConvertFrom-Json).status -ne 'ok') {
        throw 'The API image failed its liveness probe.'
    }
    $ready = Invoke-WebRequest "$origin/health/ready" -TimeoutSec 5 -SkipHttpErrorCheck
    if ($ready.StatusCode -ne 503 -or ($ready.Content | ConvertFrom-Json).status -ne 'unavailable') {
        throw 'An API container without PostgreSQL must not report readiness.'
    }
    $schema = Invoke-WebRequest "$origin/openapi/v1.json" -TimeoutSec 5 -SkipHttpErrorCheck
    if ($schema.StatusCode -ne 404) { throw 'The production image exposed the development schema.' }
} finally {
    if ($container) {
        docker container rm --force $container | Out-Null
        if ($LASTEXITCODE) { throw 'Could not remove the API check container.' }
    }
    docker image rm $image | Out-Null
    if ($LASTEXITCODE) { throw 'Could not remove the API check image tag.' }
}
