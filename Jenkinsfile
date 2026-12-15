pipeline {
    agent any

    options {
        timestamps()
        disableConcurrentBuilds()
    }

    parameters {
        string(name: 'VERSION_PREFIX', defaultValue: '1.0.0', description: 'Semantic version prefix for image tags')
        string(name: 'K8S_NAMESPACE', defaultValue: 'scm-4394', description: 'Target Kubernetes namespace')
        string(name: 'KIND_CLUSTER_NAME', defaultValue: 'kind', description: 'Kind cluster name (used only if kind is detected)')
    }

    environment {
        DOTNET_CLI_TELEMETRY_OPTOUT = '1'
        DOTNET_NOLOGO = '1'
        JWT_SIGNING_KEY = credentials('scm-4394-jwt-signing-key')
    }

    stages {
        stage('Checkout & Git Commit') {
            steps {
                checkout scm
                script {
                    def sha = powershell(
                        script: 'git rev-parse --short HEAD',
                        returnStdout: true
                    ).trim()
                    env.GIT_COMMIT_SHORT = sha
                    env.IMAGE_TAG = "${params.VERSION_PREFIX}-${sha}"
                    echo "Building from Git commit ${sha}; IMAGE_TAG=${env.IMAGE_TAG}"
                }
            }
        }

        stage('Restore & Build') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    dotnet restore SCM-4394.sln
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    dotnet build SCM-4394.sln --no-restore -c Release --disable-build-servers -m:1
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                '''
            }
        }

        stage('Test') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    dotnet test SCM-4394.sln --no-build -c Release --disable-build-servers -m:1 --logger "console;verbosity=normal" --logger "trx;LogFileName=test-results.trx"
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                '''
            }
        }

        stage('Build Docker Images') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    docker build -f src/ServiceB/Dockerfile -t "scm-4394-capacity:$env:IMAGE_TAG" .
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    docker build -f src/ServiceA/Dockerfile -t "scm-4394-enrolment:$env:IMAGE_TAG" .
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                '''
            }
        }

        stage('Load Images into Cluster') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    if (Get-Command kind -ErrorAction SilentlyContinue) {
                        $clusters = kind get clusters 2>$null
                        if ($clusters -contains $env:KIND_CLUSTER_NAME) {
                            kind load docker-image "scm-4394-capacity:$env:IMAGE_TAG" --name $env:KIND_CLUSTER_NAME
                            kind load docker-image "scm-4394-enrolment:$env:IMAGE_TAG" --name $env:KIND_CLUSTER_NAME
                            exit 0
                        }
                    }
                    if (Get-Command minikube -ErrorAction SilentlyContinue) {
                        $status = minikube status --format "{{.Host}}" 2>$null
                        if ($status -eq "Running") {
                            minikube image load "scm-4394-capacity:$env:IMAGE_TAG"
                            minikube image load "scm-4394-enrolment:$env:IMAGE_TAG"
                            exit 0
                        }
                    }
                    Write-Host "Using local Docker daemon shared with Kubernetes (e.g., Docker Desktop)."
                '''
            }
        }

        stage('Deploy to Kubernetes') {
            steps {
                powershell '''
                    $ErrorActionPreference = "Stop"
                    $ns = $env:K8S_NAMESPACE
                    kubectl apply -f k8s/namespace.yaml
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

                    kubectl create secret generic scm-4394-jwt-secret `
                        --namespace $ns `
                        --from-literal="JWT_SIGNING_KEY=$env:JWT_SIGNING_KEY" `
                        --dry-run=client -o yaml | kubectl apply -f -
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

                    kubectl apply -f k8s/service-b.yaml
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    kubectl apply -f k8s/service-a.yaml
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

                    kubectl set image deployment/seat-capacity-service seat-capacity-service="scm-4394-capacity:$env:IMAGE_TAG" -n $ns
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    kubectl set image deployment/enrolment-service enrolment-service="scm-4394-enrolment:$env:IMAGE_TAG" -n $ns
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

                    kubectl rollout status deployment/seat-capacity-service -n $ns --timeout=120s
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
                    kubectl rollout status deployment/enrolment-service -n $ns --timeout=120s
                    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

                    kubectl get pods,svc -n $ns -o wide
                '''
            }
        }
    }

    post {
        always {
            archiveArtifacts artifacts: '**/TestResults/*.trx', allowEmptyArchive: true
        }
        success {
            echo "Pipeline succeeded for commit ${env.GIT_COMMIT_SHORT} (tag ${env.IMAGE_TAG})."
        }
        failure {
            echo "Pipeline stopped due to failure."
        }
    }
}
