# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

# Restore first so the layer cache survives source changes.
COPY TinyTools.slnx ./
COPY TinyTools.Web/TinyTools.Web.csproj TinyTools.Web/
COPY TinyTools.Tests/TinyTools.Tests.csproj TinyTools.Tests/
RUN dotnet restore TinyTools.slnx

COPY TinyTools.Web/ TinyTools.Web/
COPY TinyTools.Tests/ TinyTools.Tests/
RUN dotnet publish TinyTools.Web/TinyTools.Web.csproj -c Release -o /app/publish --no-restore

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TinyTools.Web.dll"]
