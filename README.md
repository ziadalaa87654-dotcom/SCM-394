# SCM-4394 — Training: Enrolment / Seat Capacity (C# / .NET 8)

**Student ID:** `2124393`  
**Assignment Number (`N`):** `4394` (`4393 + 1`)  
**Project:** `Training: Enrolment / Seat capacity`  
**Namespace:** `scm-4394`  
**Business Rules:**
- Maximum **1 active enrolment** per team per course.
- Maximum **5 seats** per enrolment (`1` to `5`).

## Initial Seed Configuration

Stored in `assignment-config.json`:

| Resource / Course ID | Course Name | Initial Seat Capacity |
| --- | --- | --- |
| `4394-R1` | Course 4394-R1 | `4414` |
| `4394-R2` | Course 4394-R2 | `4419` |
| `4394-R3` | Course 4394-R3 | `4424` |

## Solution Structure

- `protos/seat_capacity.proto` — proto3 contract shared by both services.
- `src/Shared` — loads `assignment-config.json`.
- `src/ServiceB` — ASP.NET Core gRPC server (`Grpc.AspNetCore`, HTTP/2 on port `50051`) owning seat capacities and reservation state (`src/ServiceB/Dockerfile`).
- `src/ServiceA` — ASP.NET Core Web API (`HTTP/1.1` on port `8000`, `src/ServiceA/Dockerfile`) exposing:
  - **REST API** (`/api/enrolments`, `/api/courses`, `/api/reset`, `/health`) + Swagger/OpenAPI at `/swagger`
  - **SOAP 1.1 API** (`/soap/availability`, WSDL at `/soap/availability?wsdl` and `/soap/availability?singlewsdl`) backed by Service B via gRPC (internal, no JWT required)
  - **WebSocket API** (`/ws/enrolments`) for JSON resource subscriptions and live `CREATED` / `UPDATED` / `CANCELLED` notifications
  - **JWT Bearer Security & RBAC** protecting REST endpoints and the WebSocket handshake (`PUT`, `DELETE`, and `/api/reset` restricted to `role=admin`)
- `soap/` — executable SOAP 1.1 XML request envelopes (`get-availability-valid.xml`, `get-availability-invalid.xml`, `list-availability.xml`).
- `k8s/` — Kubernetes manifests for namespace `scm-4394`, runtime Secret template, Deployments, and Services.
- `Jenkinsfile` & `scripts/` — token generator, Docker verifier, Kubernetes rollout script, and CI/CD pipeline script.
- `clients/Scm4394.Clients` — .NET 8 console client demonstrating Tasks 3, 4, and 5.
- `tests/Scm4394.Tests` — xUnit integration, gRPC, SOAP, WebSocket, security, and state-preservation tests.
- `evidence/` — captured test/execution logs (`evidence/*.log`) and labelled screenshots (`evidence/screenshots/*.png`).

---

## Dependency Versions

- **Runtime / SDK:** `.NET 8.0` (`mcr.microsoft.com/dotnet/sdk:8.0`, `mcr.microsoft.com/dotnet/aspnet:8.0`)
- **Shared (`src/Shared/Shared.csproj`):**
  - `Google.Protobuf` `3.28.2`
  - `Grpc.Core.Api` `2.66.0`
  - `Grpc.Net.Client` `2.66.0`
  - `Grpc.Tools` `2.66.0`
- **Service B (`src/ServiceB/ServiceB.csproj`):**
  - `Grpc.AspNetCore` `2.66.0`
- **Service A (`src/ServiceA/ServiceA.csproj`):**
  - `CoreWCF.Http` `1.9.2`
  - `CoreWCF.Primitives` `1.9.2`
  - `Microsoft.AspNetCore.Authentication.JwtBearer` `8.0.10`
  - `Swashbuckle.AspNetCore` `6.9.0`
  - `Microsoft.IdentityModel.Tokens` `8.19.1`
  - `Microsoft.IdentityModel.JsonWebTokens` `8.19.1`
  - `Microsoft.IdentityModel.Protocols` `8.19.1`
  - `Microsoft.IdentityModel.Protocols.OpenIdConnect` `8.19.1`
  - `System.IdentityModel.Tokens.Jwt` `8.19.1`
- **Tests (`tests/Scm4394.Tests/Scm4394.Tests.csproj`):**
  - `Microsoft.AspNetCore.Mvc.Testing` `8.0.10`
  - `Microsoft.NET.Test.Sdk` `17.11.1`
  - `xunit` `2.9.2`
  - `xunit.runner.visualstudio` `2.8.2`

---

## Prerequisites

- **.NET 8 SDK** (or later): `dotnet --list-sdks`
- **Docker Desktop** with **WSL 2** and **Kubernetes** enabled (for Task 6):
  ```powershell
  docker version
  kubectl config get-contexts
  kubectl get nodes
  ```

---

## Step-by-Step Guide to Try Each Task

### Setup — Build & Set Runtime Secret
Never commit signing secrets to Git. Supply `JWT_SIGNING_KEY` (at least 32 bytes / 256 bits) at runtime in each terminal session:

```powershell
cd C:\Users\user\Desktop\SCM-4394
dotnet restore
dotnet build
$env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
```

---

### Task 1 & Task 2 — gRPC Capacity Service (Service B) & REST Enrolment Service (Service A)

1. **Terminal 1 — Start Service B (gRPC HTTP/2 on port `50051`):**
   ```powershell
   cd C:\Users\user\Desktop\SCM-4394
   dotnet run --project src\ServiceB\ServiceB.csproj
   ```

2. **Terminal 2 — Start Service A (REST, SOAP, WebSocket on port `8000`):**
   ```powershell
   cd C:\Users\user\Desktop\SCM-4394
   $env:GRPC_TARGET = "http://localhost:50051"
   $env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
   dotnet run --project src\ServiceA\ServiceA.csproj
   ```

3. **Terminal 3 — Try REST CRUD + Business Rules across gRPC (with Service A & B running):**
   ```powershell
   cd C:\Users\user\Desktop\SCM-4394
   $env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
   $USER_TOKEN = .\scripts\generate-token.ps1 -Role user
   $ADMIN_TOKEN = .\scripts\generate-token.ps1 -Role admin
   $userHeaders = @{ Authorization = "Bearer $USER_TOKEN"; "Content-Type" = "application/json" }
   $adminHeaders = @{ Authorization = "Bearer $ADMIN_TOKEN"; "Content-Type" = "application/json" }

   # Health & Swagger
   Invoke-RestMethod http://localhost:8000/health
   # Open Swagger UI in browser: http://localhost:8000/swagger

   # List seeded course capacities via Service B (gRPC)
   Invoke-RestMethod http://localhost:8000/api/courses -Headers $userHeaders

   # Create enrolment (reserves 3 seats on 4394-R1 -> 4411 remaining)
   $created = Invoke-RestMethod -Method Post http://localhost:8000/api/enrolments -Headers $userHeaders `
     -Body '{"team_id":"demo-team-1","course_id":"4394-R1","seats":3}'
   $created

   # Update enrolment as admin (adjusts to 5 seats -> 4409 remaining)
   Invoke-RestMethod -Method Put "http://localhost:8000/api/enrolments/$($created.id)" -Headers $adminHeaders `
     -Body '{"team_id":"demo-team-1","course_id":"4394-R1","seats":5}'

   # Cancel enrolment as admin (releases 5 seats -> 4414 remaining)
   Invoke-RestMethod -Method Delete "http://localhost:8000/api/enrolments/$($created.id)" -Headers $adminHeaders
   ```

4. **Run automated unit/gRPC/REST tests:**
   ```powershell
   dotnet test tests\Scm4394.Tests\Scm4394.Tests.csproj --filter "FullyQualifiedName~ServiceBGrpcTests|FullyQualifiedName~IntegrationRestGrpcTests"
   ```

---

### Task 3 — SOAP 1.1 Availability Service & WSDL

With Service B and Service A running:

1. **Fetch WSDL:**
   ```powershell
   curl.exe -s "http://localhost:8000/soap/availability?singlewsdl"
   ```

2. **Run the SOAP console demonstration (creates a REST enrolment, reads updated availability via SOAP without JWT, and triggers a SOAP Fault):**
   ```powershell
   dotnet run --project clients\Scm4394.Clients\Scm4394.Clients.csproj -- soap
   ```

3. **Or send raw SOAP 1.1 XML envelopes directly:**
   ```powershell
   # Valid course lookup (4394-R1)
   curl.exe -s -X POST "http://localhost:8000/soap/availability" `
     -H "Content-Type: text/xml; charset=utf-8" `
     -H "SOAPAction: `"http://scm4394.training.local/soap/availability/ISeatAvailabilitySoapService/GetCourseAvailability`"" `
     --data-binary "@soap\get-availability-valid.xml"

   # Trigger SOAP Fault (4394-INVALID)
   curl.exe -i -X POST "http://localhost:8000/soap/availability" `
     -H "Content-Type: text/xml; charset=utf-8" `
     -H "SOAPAction: `"http://scm4394.training.local/soap/availability/ISeatAvailabilitySoapService/GetCourseAvailability`"" `
     --data-binary "@soap\get-availability-invalid.xml"
   ```

4. **Run Task 3 tests:**
   ```powershell
   dotnet test tests\Scm4394.Tests\Scm4394.Tests.csproj --filter "FullyQualifiedName~Task3SoapTests"
   ```

---

### Task 4 — WebSocket Subscriptions & Live Notifications

With Service B and Service A running:

1. **Run the WebSocket demonstration (invalid subscription error, valid subscribe ack, then `CREATED`, `UPDATED`, `CANCELLED` notifications on one persistent connection):**
   ```powershell
   dotnet run --project clients\Scm4394.Clients\Scm4394.Clients.csproj -- ws
   ```

2. **Run Task 4 tests:**
   ```powershell
   dotnet test tests\Scm4394.Tests\Scm4394.Tests.csproj --filter "FullyQualifiedName~Task4WebSocketTests"
   ```

---

### Task 5 — JWT Authentication & Role-Based Access Control (RBAC)

With Service B and Service A running:

1. **Run the security demonstration (missing/invalid/expired/wrong-issuer/wrong-audience JWTs → `401`, non-admin `PUT`/`DELETE` → `403`, admin `PUT`/`DELETE` → `200`, WebSocket handshake auth checks):**
   ```powershell
   dotnet run --project clients\Scm4394.Clients\Scm4394.Clients.csproj -- security
   ```
   *(Run `soap`, `ws`, and `security` together using `-- all`.)*

2. **Run Task 5 tests (includes `Production` startup fail-fast check without `JWT_SIGNING_KEY`):**
   ```powershell
   dotnet test tests\Scm4394.Tests\Scm4394.Tests.csproj --filter "FullyQualifiedName~Task5SecurityTests"
   ```

---

### Task 6 — Containers, Kubernetes, and CI/CD

#### 6a. Build Docker Images, Run Containers & Verify Interservice Communication
*(Stop local `dotnet run` processes on ports `8000` and `50051` first so ports are free.)*
```powershell
cd C:\Users\user\Desktop\SCM-4394
$env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
.\scripts\docker-verify.ps1 -VersionTag "1.0.0" | Tee-Object -FilePath "evidence\06a-docker.log"
```
This builds `scm-4394-capacity:1.0.0` (`src/ServiceB/Dockerfile`) and `scm-4394-enrolment:1.0.0` (`src/ServiceA/Dockerfile`), runs both on `scm-4394-net`, verifies `/health`, and executes REST + gRPC + SOAP requests between the two containers. *(You can also run `docker compose up --build` using `docker-compose.yml`.)*

#### 6b. Deploy to Local Kubernetes (`scm-4394`) & Demonstrate Rolling Update / Pod Replacement
```powershell
cd C:\Users\user\Desktop\SCM-4394
$env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
.\scripts\k8s-deploy.ps1 -VersionTag "1.0.0" -RolloutTag "1.0.1" -DemoRollingUpdate | Tee-Object -FilePath "evidence\06b-kubernetes.log"

# Verify live NodePort service and Kubernetes resources
curl.exe -s http://localhost:30800/health
kubectl get all,secrets -n scm-4394
```
Manifests applied: `k8s/namespace.yaml`, runtime Secret `scm-4394-jwt-secret` (templated in `k8s/secret.yaml.template`), `k8s/service-b.yaml` (`ClusterIP` on `50051`), and `k8s/service-a.yaml` (`NodePort` `8000 -> 30800`, configured with `GRPC_TARGET=http://seat-capacity-service.scm-4394.svc.cluster.local:50051`).

#### 6c. Automated Build / Test / Deploy Pipeline (from Git Commit)
- **Local automated pipeline script** (reads Git `HEAD`, builds `Release`, runs all tests and stops on any failure, builds & loads `1.0.0-<git-sha>` images, deploys to `scm-4394`, and writes `evidence/06c-pipeline.log`):
  ```powershell
  cd C:\Users\user\Desktop\SCM-4394
  $env:JWT_SIGNING_KEY = "scm4394-demo-runtime-secret-key-32bytes"
  .\scripts\ci-cd-pipeline.ps1
  ```
  *(Pass `-AllowDirty` if you have uncommitted local edits.)*
- **Jenkins pipeline (`Jenkinsfile`):**
  1. Open Jenkins at `http://localhost:8080`.
  2. Add a **Secret text** credential with ID `scm-4394-jwt-signing-key`.
  3. Create a **Pipeline** job pointing to `C:\Users\user\Desktop\SCM-4394` (`Jenkinsfile`) and run **Build with Parameters**.

---

### Task 7 — Executable Tests & Live Demonstration

#### 7a. Run All Executable Verification Tests
```powershell
cd C:\Users\user\Desktop\SCM-4394
dotnet test SCM-4394.sln --logger "console;verbosity=normal" | Tee-Object -FilePath "evidence\07a-test-results.log"
```
Covers REST CRUD, business-rule boundaries (`1..5` seats, max 1 active enrolment per team/course), insufficient capacity, gRPC failure (`503`), SOAP response/fault, WebSocket notifications, JWT rejection, `403` role restrictions, and explicit verification that failed operations leave state unchanged (`tests/Scm4394.Tests/Task7VerificationTests.cs`).

#### 7b. Live Individual Demonstration Change
1. Apply the requested code or configuration change (for example, updating `initialCapacity` or `maxSeatsPerEnrolment` in `assignment-config.json`, or modifying an endpoint/validation rule).
2. Run the relevant test(s):
   ```powershell
   dotnet test tests\Scm4394.Tests\Scm4394.Tests.csproj --filter "FullyQualifiedName~Task7VerificationTests"
   ```
3. Optionally rebuild and redeploy to Kubernetes via `.\scripts\ci-cd-pipeline.ps1 -AllowDirty`.

---

## Sources of External Code

- All application, test, client, container, Kubernetes, and automation code in this repository was written specifically for this assignment.
- Official frameworks and libraries are consumed via NuGet and container base images listed under **Dependency Versions** above (Microsoft ASP.NET Core / .NET 8, gRPC for .NET, CoreWCF, Swashbuckle/Swagger, Microsoft IdentityModel JWT, and xUnit). No external assignment solutions or third-party code snippets were copied.
