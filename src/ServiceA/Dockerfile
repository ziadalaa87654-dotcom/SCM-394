# syntax=docker/dockerfile:1
FROM mcr.microsoft.com/dotnet/sdk:8.0 AS build
WORKDIR /src

# Copy project files and proto contract first for layer caching
COPY protos/seat_capacity.proto protos/seat_capacity.proto
COPY src/Shared/Shared.csproj src/Shared/
COPY src/ServiceA/ServiceA.csproj src/ServiceA/
RUN dotnet restore src/ServiceA/ServiceA.csproj

# Copy source and publish Release build
COPY src/Shared/ src/Shared/
COPY src/ServiceA/ src/ServiceA/
COPY assignment-config.json assignment-config.json
RUN dotnet publish src/ServiceA/ServiceA.csproj -c Release -o /app/publish --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:8.0 AS final
WORKDIR /app

COPY --from=build /app/publish ./
COPY assignment-config.json /app/assignment-config.json

ENV ASPNETCORE_ENVIRONMENT=Production
ENV REST_PORT=8000
ENV ASSIGNMENT_CONFIG_PATH=/app/assignment-config.json
ENV GRPC_TARGET=http://seat-capacity-service:50051
ENV JWT_ISSUER=scm-4394-auth
ENV JWT_AUDIENCE=scm-4394-api

EXPOSE 8000
USER app
ENTRYPOINT ["dotnet", "ServiceA.dll"]
