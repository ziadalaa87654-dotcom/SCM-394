param(
    [string]$VersionTag = "1.0.0",
    [string]$RolloutTag = "1.0.1",
    [string]$Namespace = "scm-4394",
    [string]$KindClusterName = "kind",
    [string]$SigningKey = $env:JWT_SIGNING_KEY,
    [switch]$DemoRollingUpdate
)

function Load-ImageIfNeeded([string]$ImageRef, [string]$ClusterName) {
    if (Get-Command kind -ErrorAction SilentlyContinue) {
        $clusters = kind get clusters 2>$null
        if ($clusters -contains $ClusterName) {
            Write-Host "Loading $ImageRef into kind cluster '$ClusterName'..."
            kind load docker-image $ImageRef --name $ClusterName
            if ($LASTEXITCODE -ne 0) { throw "Failed to load $ImageRef into kind." }
            return
        }
    }
    if (Get-Command minikube -ErrorAction SilentlyContinue) {
        $status = minikube status --format "{{.Host}}" 2>$null
        if ($status -eq "Running") {
            Write-Host "Loading $ImageRef into minikube..."
            minikube image load $ImageRef
            if ($LASTEXITCODE -ne 0) { throw "Failed to load $ImageRef into minikube." }
        }
    }
}

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    if (-not (Get-Command kubectl -ErrorAction SilentlyContinue)) {
        throw "kubectl is not installed or not in PATH."
    }

    $kubeContext = (kubectl config current-context 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($kubeContext)) {
        throw "No Kubernetes context configured (~/.kube/config). Enable Kubernetes in Docker Desktop (Settings -> Kubernetes -> Enable Kubernetes -> Apply & Restart) or start kind/minikube."
    }
    Write-Host "Using Kubernetes context: $kubeContext"

    if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
        throw "JWT_SIGNING_KEY must be set in the environment (at least 32 bytes) to create the Kubernetes Secret."
    }

    Write-Host "=== 1. Applying namespace $Namespace ==="
    kubectl apply -f k8s/namespace.yaml
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply namespace." }

    Write-Host "`n=== 2. Creating/updating runtime Secret scm-4394-jwt-secret ==="
    kubectl create secret generic scm-4394-jwt-secret `
        --namespace $Namespace `
        --from-literal="JWT_SIGNING_KEY=$SigningKey" `
        --dry-run=client -o yaml | kubectl apply -f -
    if ($LASTEXITCODE -ne 0) { throw "Failed to apply Kubernetes Secret." }

    Write-Host "`n=== 3. Deploying Service B and Service A ==="
    Load-ImageIfNeeded "scm-4394-capacity:$VersionTag" $KindClusterName
    Load-ImageIfNeeded "scm-4394-enrolment:$VersionTag" $KindClusterName

    kubectl apply -f k8s/service-b.yaml
    if ($LASTEXITCODE -ne 0) { throw "Failed to deploy Service B." }

    kubectl apply -f k8s/service-a.yaml
    if ($LASTEXITCODE -ne 0) { throw "Failed to deploy Service A." }

    if ($VersionTag -ne "1.0.0") {
        kubectl set image deployment/seat-capacity-service seat-capacity-service="scm-4394-capacity:$VersionTag" -n $Namespace
        kubectl set image deployment/enrolment-service enrolment-service="scm-4394-enrolment:$VersionTag" -n $Namespace
    }

    Write-Host "`n=== 4. Waiting for rollouts to become ready ==="
    kubectl rollout status deployment/seat-capacity-service -n $Namespace --timeout=120s
    if ($LASTEXITCODE -ne 0) { throw "Service B rollout failed." }

    kubectl rollout status deployment/enrolment-service -n $Namespace --timeout=120s
    if ($LASTEXITCODE -ne 0) { throw "Service A rollout failed." }

    kubectl get all -n $Namespace

    if ($DemoRollingUpdate) {
        Write-Host "`n=== 5. Demonstrating Rolling Update ($VersionTag -> $RolloutTag) ==="
        if (Get-Command docker -ErrorAction SilentlyContinue) {
            docker tag "scm-4394-enrolment:$VersionTag" "scm-4394-enrolment:$RolloutTag"
            Load-ImageIfNeeded "scm-4394-enrolment:$RolloutTag" $KindClusterName
        }
        kubectl set image deployment/enrolment-service enrolment-service="scm-4394-enrolment:$RolloutTag" -n $Namespace
        kubectl rollout status deployment/enrolment-service -n $Namespace --timeout=120s
        kubectl rollout history deployment/enrolment-service -n $Namespace

        Write-Host "`n=== 6. Demonstrating Pod Replacement ==="
        $podName = kubectl get pods -n $Namespace -l app=enrolment-service -o jsonpath="{.items[0].metadata.name}"
        Write-Host "Deleting pod $podName to trigger Deployment replacement..."
        kubectl delete pod $podName -n $Namespace
        kubectl rollout status deployment/enrolment-service -n $Namespace --timeout=120s
        kubectl get pods -n $Namespace -o wide
    }
}
finally {
    Pop-Location
}
