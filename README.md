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
- `src/ServiceB` — ASP.NET Core gRPC server (`Grpc.AspNetCore`, HTTP/2 on port `50051`) owning seat capacities and reservation state.
- `src/ServiceA` — ASP.NET Core Web API (`HTTP/1.1` on port `8000`) exposing:
  - **REST API** (`/api/enrolments`, `/api/courses`, `/api/reset`, `/health`) + Swagger/OpenAPI at `/swagger`
  - **SOAP 1.1 API** (`/soap/availability`, WSDL at `/soap/availability?wsdl` and `/soap/availability?singlewsdl`) backed by Service B via gRPC (internal, no JWT required)
  - **WebSocket API** (`/ws/enrolments`) for JSON resource subscriptions and live `CREATED` / `UPDATED` / `CANCELLED` notifications
  - **JWT Bearer Security & RBAC** protecting REST endpoints and the WebSocket handshake (`PUT`, `DELETE`, and `/api/reset` restricted to `role=admin`)
- `soap/` — executable SOAP 1.1 XML request envelopes (`get-availability-valid.xml`, `get-availability-invalid.xml`, `list-availability.xml`).
- `scripts/generate-token.ps1` — local HS256 JWT generator reading `JWT_SIGNING_KEY` from runtime environment variables (no secrets stored in Git).
- `clients/Scm4394.Clients` — .NET 8 console client demonstrating Task 3 (SOAP + Fault), Task 4 (persistent WebSocket subscriptions & notifications on the same open connection), and Task 5 (JWT validation & `403 Forbidden` for non-admin tokens).
- `tests/Scm4394.Tests` — xUnit integration & gRPC tests using `WebApplicationFactory`.

## Prerequisites

Install **.NET 8 SDK** (or later):
```powershell
dotnet --list-sdks
```

## Build and Test

```powershell
cd C:\Users\user\Desktop\SCM-4394
dotnet restore
dotnet build
dotnet test
```

## Runtime Secret Setup (Task 5)

Never commit signing secrets to Git. Supply `JWT_SIGNING_KEY` (at least 32 bytes / 256 bits) at runtime before starting Service A and generating tokens. Service A fails fast and will not start in `Production` mode without `JWT_SIGNING_KEY`.

```powershell
$env:JWT_SIGNING_KEY = "replace-with-runtime-32-plus-byte-signing-secret"
```

## Run Both Services Independently

**Terminal 1 — Service B (gRPC HTTP/2 on port `50051`, internal):**
```powershell
cd C:\Users\user\Desktop\SCM-4394
dotnet run --project src\ServiceB\ServiceB.csproj
```

**Terminal 2 — Service A (REST, SOAP 1.1, WebSocket over HTTP/1.1 on port `8000`):**
```powershell
cd C:\Users\user\Desktop\SCM-4394
$env:GRPC_TARGET = "http://localhost:50051"
$env:JWT_SIGNING_KEY = "replace-with-runtime-32-plus-byte-signing-secret"
dotnet run --project src\ServiceA\ServiceA.csproj
```

Swagger UI is available at `http://localhost:8000/swagger` (with Bearer JWT authorization support).

## Token Generation & API Verification

Generate dummy `user` and `admin` JWTs at runtime:
```powershell
$env:JWT_SIGNING_KEY = "replace-with-runtime-32-plus-byte-signing-secret"
$USER_TOKEN = .\scripts\generate-token.ps1 -Role user
$ADMIN_TOKEN = .\scripts\generate-token.ps1 -Role admin
```

### Run the .NET Console Demonstration Client (Tasks 3, 4 & 5)
```powershell
cd C:\Users\user\Desktop\SCM-4394
$env:JWT_SIGNING_KEY = "replace-with-runtime-32-plus-byte-signing-secret"
dotnet run --project clients\Scm4394.Clients\Scm4394.Clients.csproj -- all
# Or run individual tasks: soap | ws | security
```

### Executable SOAP 1.1 XML Requests (`curl.exe`)
Fetch WSDL:
```powershell
curl.exe -s "http://localhost:8000/soap/availability?singlewsdl"
```

Query availability after a REST enrolment (`4394-R1`):
```powershell
curl.exe -s -X POST "http://localhost:8000/soap/availability" `
  -H "Content-Type: text/xml; charset=utf-8" `
  -H "SOAPAction: `"http://scm4394.training.local/soap/availability/ISeatAvailabilitySoapService/GetCourseAvailability`"" `
  --data-binary "@soap\get-availability-valid.xml"
```

Trigger a SOAP Fault for an invalid resource ID (`4394-INVALID`):
```powershell
curl.exe -i -X POST "http://localhost:8000/soap/availability" `
  -H "Content-Type: text/xml; charset=utf-8" `
  -H "SOAPAction: `"http://scm4394.training.local/soap/availability/ISeatAvailabilitySoapService/GetCourseAvailability`"" `
  --data-binary "@soap\get-availability-invalid.xml"
```
