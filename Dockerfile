# Single source of truth for the tools both the runtime stage and the CI test
# stage apt-install, so they can't drift apart. Re-declared (ARGs don't
# inherit across stages) in each stage that uses it.
ARG APT_TOOLS="libreoffice-writer-nogui fonts-liberation2 fonts-crosextra-carlito fonts-crosextra-caladea potrace"

# npm stage: assembles the generated web assets under
# TinyTools.Web/wwwroot/lib (pdf.js + Bootstrap) from the pinned npm
# dependencies — the postinstall hook runs scripts/copy-pdfjs.mjs and
# scripts/copy-bootstrap.mjs. pdfjs-dist needs Node >= 22.13 — newer than the
# SDK image's apt nodejs — so it gets its own stage; the build stage just
# copies the assembled directory in. Kept ABOVE build because BuildKit
# refuses forward stage references.
FROM node:24-slim AS webassets
WORKDIR /repo
COPY package.json package-lock.json ./
COPY scripts/copy-pdfjs.mjs scripts/copy-bootstrap.mjs scripts/
RUN npm ci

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
# The generated web assets (pdf.js, Bootstrap) are not committed: copied in
# whole from the webassets stage (the repo's own wwwroot/lib is git-ignored
# and .dockerignored, so the copy above never carries them).
COPY --from=webassets /repo/TinyTools.Web/wwwroot/lib TinyTools.Web/wwwroot/lib/
# Pin the RID to the build architecture: Magick.NET-Q16-AnyCPU otherwise copies
# every supported RID's native ImageMagick (~300 MB) into the publish output.
RUN arch=$(dpkg --print-architecture | sed 's/^amd64$/x64/') \
 && dotnet publish TinyTools.Web/TinyTools.Web.csproj -c Release -o /app/publish --no-restore \
      -r linux-$arch --self-contained false

# CI-only stage (built explicitly via --target ci-test by the `test` job in
# .github/workflows/ci.yml; never the default target, so production builds
# and `docker compose up` never see it). Runs the full test suite inside a
# Linux container with the same tools the runtime stage installs, so the
# LibreOffice/potrace-backed converters execute for real instead of skipping
# via TestFiles.LibreOfficeAvailable. Kept ABOVE runtime because BuildKit
# refuses forward stage references.
FROM build AS ci-test
ARG APT_TOOLS
RUN apt-get update \
 && apt-get install -y --no-install-recommends $APT_TOOLS \
 && rm -rf /var/lib/apt/lists/*

WORKDIR /src
# Re-copy for the test project; the restore must precede source copies so the
# layer cache survives code changes (same trick as above).
COPY TinyTools.slnx ./
COPY TinyTools.Tests/TinyTools.Tests.csproj TinyTools.Tests/
RUN dotnet restore TinyTools.slnx
COPY TinyTools.Tests/ TinyTools.Tests/

CMD ["dotnet", "test", "TinyTools.slnx", "-c", "Release", "--no-restore"]

# Runtime stage
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1

# Headless LibreOffice powers the DOCX->PDF converter; the font packages are
# metric-compatible clones that keep DOCX layouts from drifting (they also let
# Svg.Skia render SVG <text>). potrace powers raster->SVG. Magick.NET ships
# its own native ImageMagick binaries via NuGet, so it needs no apt packages.
# Same package list as the ci-test stage (APT_TOOLS above).
ARG APT_TOOLS
RUN apt-get update \
 && apt-get install -y --no-install-recommends $APT_TOOLS \
 && rm -rf /var/lib/apt/lists/*

COPY --from=build /app/publish .
ENTRYPOINT ["dotnet", "TinyTools.Web.dll"]
