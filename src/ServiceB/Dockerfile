# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project files and proto contract first for layer caching
COPY protos/seat_capacity.proto protos/seat_capacity.proto
COPY src/Shared/Shared.csproj src/Shared/
COPY src/ServiceB/ServiceB.csproj src/ServiceB/
RUN dotnet restore src/ServiceB/ServiceB.csproj

# Copy source and publish Release build
COPY src/Shared/ src/Shared/
COPY src/ServiceB/ src/ServiceB/
COPY assignment-config.json assignment-config.json
RUN dotnet publish src/ServiceB/ServiceB.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

COPY --from=build /app/publish ./
COPY assignment-config.json /app/assignment-config.json

ENV ASPNETCORE_ENVIRONMENT=Production
ENV GRPC_PORT=50051
ENV ASSIGNMENT_CONFIG_PATH=/app/assignment-config.json

EXPOSE 50051
USER app
ENTRYPOINT ["dotnet", "ServiceB.dll"]
