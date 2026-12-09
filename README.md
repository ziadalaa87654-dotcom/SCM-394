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
- `src/ServiceA` — ASP.NET Core Web API (`HTTP/1.1` on port `8000`, Swagger/OpenAPI at `/swagger`) owning enrolment transactions and calling Service B via generated `SeatCapacityServiceClient`.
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

## Run Both Services Independently

**Terminal 1 — Service B (gRPC HTTP/2 on port `50051`):**
```powershell
cd C:\Users\user\Desktop\SCM-4394
dotnet run --project src\ServiceB\ServiceB.csproj
```

**Terminal 2 — Service A (REST HTTP/1.1 on port `8000`):**
```powershell
cd C:\Users\user\Desktop\SCM-4394
$env:GRPC_TARGET="http://localhost:50051"
dotnet run --project src\ServiceA\ServiceA.csproj
```

Swagger UI will be available at `http://localhost:8000/swagger`.
