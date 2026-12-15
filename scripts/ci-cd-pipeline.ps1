param(
    [string]$VersionPrefix = "1.0.0",
    [string]$Namespace = "scm-4394",
    [string]$KindClusterName = "kind",
    [string]$SigningKey = $env:JWT_SIGNING_KEY,
    [string]$LogPath = "evidence\06c-pipeline.log",
    [switch]$SkipRestore,
    [switch]$AllowDirty
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

$RepoRoot = Split-Path -Parent $PSScriptRoot
Push-Location $RepoRoot
try {
    $resolvedLogPath = if ([System.IO.Path]::IsPathRooted($LogPath)) { $LogPath } else { Join-Path $RepoRoot $LogPath }
    $logDir = Split-Path -Parent $resolvedLogPath
    if (-not (Test-Path $logDir)) {
        New-Item -ItemType Directory -Path $logDir -Force | Out-Null
    }
    "" | Set-Content -Path $resolvedLogPath -Encoding UTF8

    function Write-Log([string]$Message) {
        $line = "[{0}] {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $Message
        Write-Host $line
        Add-Content -Path $resolvedLogPath -Value $line -Encoding UTF8
    }

    function Invoke-Stage([string]$Name, [scriptblock]$Action) {
        Write-Log "=== STAGE: $Name ==="
        $prevPref = $ErrorActionPreference
        $ErrorActionPreference = "Continue"
        try {
            & $Action 2>&1 | ForEach-Object {
                $text = $_.ToString()
                Write-Host $text
                Add-Content -Path $resolvedLogPath -Value $text -Encoding UTF8
            }
            $exitCode = $LASTEXITCODE
        }
        finally {
            $ErrorActionPreference = $prevPref
        }
        if ($exitCode -ne 0) {
            throw "Stage '$Name' failed with exit code $exitCode. Pipeline stopped."
        }
    }

    Write-Log "Starting automated CI/CD pipeline in $RepoRoot"

    # 1. Verify Git commit
    if (-not (Get-Command git -ErrorAction SilentlyContinue)) {
        throw "git is not installed or not in PATH."
    }
    $commitSha = (git rev-parse --short HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($commitSha)) {
        throw "Unable to resolve current Git commit SHA."
    }
    if (-not $AllowDirty) {
        $dirty = git status --porcelain
        if (-not [string]::IsNullOrWhiteSpace(($dirty -join ""))) {
            Write-Log "WARNING: Working tree has uncommitted changes (pass -AllowDirty to suppress). Continuing with HEAD $commitSha."
        }
    }
    $imageTag = "$VersionPrefix-$commitSha"
    Write-Log "Git commit: $commitSha | Version tag: $imageTag"

    # 2. Restore & Build
    Invoke-Stage "Restore & Build" {
        if (-not $SkipRestore) {
            dotnet restore SCM-4394.sln --disable-build-servers -m:1
            if ($LASTEXITCODE -ne 0) { return }
        }
        dotnet build SCM-4394.sln --no-restore -c Release --disable-build-servers -m:1
    }

    # 3. Run automated tests (stop immediately on failure)
    Invoke-Stage "Automated Tests" {
        dotnet test SCM-4394.sln --no-build -c Release --disable-build-servers -m:1 --logger "console;verbosity=normal"
    }

    # 4. Verify container/cluster prerequisites before image build & deploy
    if (-not (Get-Command docker -ErrorAction SilentlyContinue)) {
        throw "Docker CLI ('docker') is not installed or not in PATH. Stopping before image build."
    }
    if (-not (Get-Command kubectl -ErrorAction SilentlyContinue)) {
        throw "Kubernetes CLI ('kubectl') is not installed or not in PATH. Stopping before cluster deploy."
    }
    $kubeContext = (kubectl config current-context 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($kubeContext)) {
        throw "No Kubernetes context configured (~/.kube/config). Enable Kubernetes in Docker Desktop (Settings -> Kubernetes -> Enable Kubernetes) or start kind/minikube."
    }
    if ([string]::IsNullOrWhiteSpace($SigningKey) -or [System.Text.Encoding]::UTF8.GetByteCount($SigningKey) -lt 32) {
        throw "JWT_SIGNING_KEY (>= 32 bytes) must be set in environment or passed via -SigningKey."
    }

    # 5. Build version-tagged images after successful tests
    $imageB = "scm-4394-capacity:$imageTag"
    $imageA = "scm-4394-enrolment:$imageTag"
    Invoke-Stage "Build Docker Images ($imageTag)" {
        docker build -f src/ServiceB/Dockerfile -t $imageB .
        if ($LASTEXITCODE -ne 0) { return }
        docker build -f src/ServiceA/Dockerfile -t $imageA .
    }

    # 6. Load images into local Kubernetes cluster (kind / minikube / Docker Desktop)
    Invoke-Stage "Load Images into Cluster" {
        $loaded = $false
        if (Get-Command kind -ErrorAction SilentlyContinue) {
            $clusters = kind get clusters 2>$null
            if ($clusters -contains $KindClusterName) {
                kind load docker-image $imageB --name $KindClusterName
                if ($LASTEXITCODE -ne 0) { return }
                kind load docker-image $imageA --name $KindClusterName
                $loaded = $true
            }
        }
        if (-not $loaded -and (Get-Command minikube -ErrorAction SilentlyContinue)) {
            $status = minikube status --format "{{.Host}}" 2>$null
            if ($status -eq "Running") {
                minikube image load $imageB
                if ($LASTEXITCODE -ne 0) { return }
                minikube image load $imageA
                $loaded = $true
            }
        }
        if (-not $loaded) {
            Write-Output "Using local Docker daemon shared with Kubernetes (Docker Desktop)."
        }
    }

    # 7. Deploy to Kubernetes cluster
    Invoke-Stage "Deploy to Kubernetes ($Namespace)" {
        kubectl apply -f k8s/namespace.yaml
        if ($LASTEXITCODE -ne 0) { return }

        kubectl create secret generic scm-4394-jwt-secret `
            --namespace $Namespace `
            --from-literal="JWT_SIGNING_KEY=$SigningKey" `
            --dry-run=client -o yaml | kubectl apply -f -
        if ($LASTEXITCODE -ne 0) { return }

        kubectl apply -f k8s/service-b.yaml
        if ($LASTEXITCODE -ne 0) { return }
        kubectl apply -f k8s/service-a.yaml
        if ($LASTEXITCODE -ne 0) { return }

        kubectl set image deployment/seat-capacity-service seat-capacity-service=$imageB -n $Namespace
        if ($LASTEXITCODE -ne 0) { return }
        kubectl set image deployment/enrolment-service enrolment-service=$imageA -n $Namespace
        if ($LASTEXITCODE -ne 0) { return }

        kubectl rollout status deployment/seat-capacity-service -n $Namespace --timeout=120s
        if ($LASTEXITCODE -ne 0) { return }
        kubectl rollout status deployment/enrolment-service -n $Namespace --timeout=120s
        if ($LASTEXITCODE -ne 0) { return }

        kubectl get pods,svc -n $Namespace -o wide
    }

    Write-Log "Pipeline completed successfully for commit $commitSha ($imageTag)."
}
catch {
    $errMsg = $_.Exception.Message
    Write-Host "PIPELINE FAILED: $errMsg" -ForegroundColor Red
    if ($resolvedLogPath -and (Test-Path $resolvedLogPath)) {
        Add-Content -Path $resolvedLogPath -Value ("[{0}] PIPELINE FAILED: {1}" -f (Get-Date -Format "yyyy-MM-dd HH:mm:ss"), $errMsg) -Encoding UTF8
    }
    exit 1
}
finally {
    Pop-Location
}
