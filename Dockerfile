# ============================================================
# FabricSPN — .NET 9 Web API (Foundry agent via service principal)
#
# Build (from FabricSPN/ folder):
#   docker build -t fabricspn:latest .
#
# Run (provide SP creds + config via env vars):
#   docker run -p 8080:8080 \
#     -e AZURE_TENANT_ID=... \
#     -e AZURE_CLIENT_ID=... \
#     -e AZURE_CLIENT_SECRET=... \
#     -e Foundry__ProjectEndpoint=https://acct.services.ai.azure.com/api/projects/proj \
#     -e Foundry__FabricConnectionId=/subscriptions/.../connections/myFabric \
#     fabricspn:latest
# ============================================================

# ── Build stage ─────────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/sdk:9.0 AS build
WORKDIR /src

COPY src/FabricSPN.csproj ./
RUN dotnet restore FabricSPN.csproj

COPY src/ ./
RUN dotnet publish FabricSPN.csproj -c Release -o /app /p:UseAppHost=false

# ── Runtime stage ───────────────────────────────────────────
FROM mcr.microsoft.com/dotnet/aspnet:9.0 AS runtime
WORKDIR /app
COPY --from=build /app ./

ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080

ENTRYPOINT ["dotnet", "FabricSPN.dll"]
