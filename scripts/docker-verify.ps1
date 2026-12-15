param(
    [string]$VersionTag = "1.0.0",
    [string]$SigningKey = $env:JWT_SIGNING_KEY,
    [switch]$KeepRunning
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI ('docker') is not installed or not in PATH. Install/start Docker Desktop first."
    }

    if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
        throw "JWT_SIGNING_KEY must be set in the environment (at least 32 bytes) before running containers."
    }

    $env:JWT_SIGNING_KEY = $SigningKey
    $imageA = "scm-4394-enrolment:$VersionTag"
    $imageB = "scm-4394-capacity:$VersionTag"
    $network = "scm-4394-net"
    $containerA = "scm-4394-enrolment"
    $containerB = "scm-4394-capacity"

    Write-Output "=== 1. Building version-tagged Docker images ($VersionTag) ==="
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        docker build --progress=plain -f src/ServiceB/Dockerfile -t $imageB . 2>&1 | ForEach-Object { $_.ToString() }
        if ($LASTEXITCODE -ne 0) { throw "Docker build failed for Service B." }

        docker build --progress=plain -f src/ServiceA/Dockerfile -t $imageA . 2>&1 | ForEach-Object { $_.ToString() }
        if ($LASTEXITCODE -ne 0) { throw "Docker build failed for Service A." }
    }
    finally {
        $ErrorActionPreference = $prevPref
    }

    docker images --filter "reference=scm-4394-*"

    Write-Output "`n=== 2. Creating bridge network and starting containers ==="
    docker rm -f $containerA $containerB 2>$null | Out-Null
    $netExists = docker network ls --filter "name=^${network}$" --format "{{.Name}}"
    if (-not $netExists) {
        docker network create $network | Out-Null
    }

    docker run -d --name $containerB --network $network -p 50051:50051 `
        -e ASPNETCORE_ENVIRONMENT=Production `
        -e GRPC_PORT=50051 `
        $imageB | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to start $containerB." }

    docker run -d --name $containerA --network $network -p 8000:8000 `
        -e ASPNETCORE_ENVIRONMENT=Production `
        -e REST_PORT=8000 `
        -e GRPC_TARGET="http://${containerB}:50051" `
        -e JWT_ISSUER=scm-4394-auth `
        -e JWT_AUDIENCE=scm-4394-api `
        -e JWT_SIGNING_KEY=$SigningKey `
        $imageA | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Failed to start $containerA." }

    Write-Output "Waiting for Service A /health..."
    $healthy = $false
    for ($i = 0; $i -lt 30; $i++) {
        try {
            $resp = Invoke-RestMethod -Uri "http://localhost:8000/health" -TimeoutSec 2
            if ($resp.status -eq "ok") {
                $healthy = $true
                break
            }
        } catch {
            Start-Sleep -Seconds 1
        }
    }
    if (-not $healthy) {
        docker logs $containerA
        docker logs $containerB
        throw "Service A did not become healthy within 30 seconds."
    }

    Write-Output "`n=== 3. Verifying interservice communication (Service A -> Service B gRPC) ==="
    $adminToken = & "$PSScriptRoot\generate-token.ps1" -Role admin
    $headers = @{ Authorization = "Bearer $adminToken"; "Content-Type" = "application/json" }

    # Reset state across both services via gRPC
    $resetResp = Invoke-RestMethod -Method Post -Uri "http://localhost:8000/api/reset" -Headers $headers
    Write-Output "Reset OK: $($resetResp.message)"

    # Create enrolment in Service A (reserves 3 seats in Service B over gRPC)
    $createBody = '{"team_id":"docker-team-1","course_id":"4394-R1","seats":3}'
    $created = Invoke-RestMethod -Method Post -Uri "http://localhost:8000/api/enrolments" -Headers $headers -Body $createBody
    Write-Output "Created enrolment $($created.id): remaining_capacity=$($created.remaining_capacity)"

    # Query Service B availability via Service A REST
    $course = Invoke-RestMethod -Method Get -Uri "http://localhost:8000/api/courses/4394-R1" -Headers $headers
    Write-Output "Service A -> Service B GET /api/courses/4394-R1: available_seats=$($course.available_seats), reserved_seats=$($course.reserved_seats)"
    if ($course.available_seats -ne 4411 -or $course.reserved_seats -ne 3) {
        throw "Unexpected capacity state after enrolment creation."
    }

    # Verify SOAP endpoint queries Service B via gRPC
    $soapEnvelope = Get-Content -Raw "soap\get-availability-valid.xml"
    $soapHeaders = @{
        "Content-Type" = "text/xml; charset=utf-8"
        "SOAPAction"   = '"http://scm4394.training.local/soap/availability/ISeatAvailabilitySoapService/GetCourseAvailability"'
    }
    $soapResp = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://localhost:8000/soap/availability" -Headers $soapHeaders -Body $soapEnvelope
    Write-Output "SOAP HTTP $(( [int]$soapResp.StatusCode )) response received ($($soapResp.Content.Length) bytes)."

    Write-Output "`n=== Container logs (tail) ==="
    $prevPref = $ErrorActionPreference
    $ErrorActionPreference = "Continue"
    try {
        docker logs --tail 10 $containerB 2>&1 | ForEach-Object { $_.ToString() }
        docker logs --tail 10 $containerA 2>&1 | ForEach-Object { $_.ToString() }
    }
    finally {
        $ErrorActionPreference = $prevPref
    }

    if (-not $KeepRunning) {
        Write-Output "`n=== Cleaning up test containers ==="
        docker rm -f $containerA $containerB | Out-Null
    }
}
finally {
    Pop-Location
}
