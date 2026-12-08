# Build stage
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    DOTNET_NOLOGO=1

# Restore first so the layer cache survives source changes. The restore must be
# RID-pinned: Magick.NET and SkiaSharp select their native assets through
# RID-conditional NuGet groups, and a plain restore's assets file has no
# 'net10.0/linux-<arch>' target for the publish step (NETSDK1047).
COPY TinyTools.Web/TinyTools.Web.csproj TinyTools.Web/
RUN arch=$(dpkg --print-architecture | sed 's/^amd64$/x64/') \
 && dotnet restore TinyTools.Web/TinyTools.Web.csproj -r linux-$arch

COPY TinyTools.Web/ TinyTools.Web/
# Pin the RID to the build architecture: Magick.NET-Q16-AnyCPU otherwise copies
# every supported RID's native ImageMagick (~300 MB) into the publish output.
RUN arch=$(dpkg --print-architecture | sed 's/^amd64$/x64/') \
 && dotnet publish TinyTools.Web/TinyTools.Web.csproj -c Release -o /app/publish --no-restore \
      -r linux-$arch --self-contained false

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

# Headless LibreOffice powers the DOCX->PDF converter; the font packages are
# metric-compatible clones that keep DOCX layouts from drifting (they also let
# Svg.Skia render SVG <text>). potrace powers raster->SVG. Magick.NET ships
# its own native ImageMagick binaries via NuGet, so it needs no apt packages.
RUN apt-get update \
 && apt-get install -y --no-install-recommends \
      libreoffice-writer-nogui fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea \
      potrace \
 && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TinyTools.Web.dll"]
