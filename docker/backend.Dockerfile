# syntax=docker/dockerfile:1
# The API is the last stage and has no processor in it. `--target processor` is the image of the isolated Job that checks
# uploads, and `--target local` is both in one, for Docker Compose.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0@sha256:20ea3ff66cb468380b277c332b64cf816a385e44179a11f43fbd9385de4b0f60 AS build
WORKDIR /src
COPY backend/NuGet.Config ./
COPY backend/Ayrport.Domain/Ayrport.Domain.csproj backend/Ayrport.Domain/packages.lock.json Ayrport.Domain/
COPY backend/Ayrport.Application/Ayrport.Application.csproj backend/Ayrport.Application/packages.lock.json Ayrport.Application/
COPY backend/Ayrport.Infrastructure/Ayrport.Infrastructure.csproj backend/Ayrport.Infrastructure/packages.lock.json Ayrport.Infrastructure/
COPY backend/Ayrport.Api/Ayrport.Api.csproj backend/Ayrport.Api/packages.lock.json Ayrport.Api/
COPY backend/Ayrport.Processor/Ayrport.Processor.csproj backend/Ayrport.Processor/packages.lock.json Ayrport.Processor/
RUN dotnet restore Ayrport.Api/Ayrport.Api.csproj --locked-mode
RUN dotnet restore Ayrport.Processor/Ayrport.Processor.csproj --locked-mode
COPY backend/ ./
COPY spa/ayrport/public/sdk/ayrport-stories.zip spa/ayrport/public/sdk/ayrport.v2.js /spa/ayrport/public/sdk/
COPY spa/ayrport/public/studio-kit/v1/ /spa/ayrport/public/studio-kit/v1/
ARG VERSION=0.0.0-dev
RUN dotnet publish Ayrport.Api/Ayrport.Api.csproj \
      --configuration Release --self-contained false --no-restore \
      --output /app -p:UseAppHost=false -p:Version="$VERSION" \
      -p:InformationalVersion="$VERSION" -p:IncludeSourceRevisionInInformationalVersion=false
RUN dotnet publish Ayrport.Processor/Ayrport.Processor.csproj \
      --configuration Release --self-contained false --no-restore \
      --output /processor -p:UseAppHost=false -p:Version="$VERSION" \
      -p:InformationalVersion="$VERSION" -p:IncludeSourceRevisionInInformationalVersion=false

# The graphics packages also carry Windows symbols and builds for other
# operating systems. Keep only the target glibc libraries in the runtime layer.
ARG TARGETARCH
RUN set -eu; \
    case "$TARGETARCH" in amd64) rid=linux-x64 ;; arm64) rid=linux-arm64 ;; *) exit 1 ;; esac; \
    test -s /processor/runtimes/$rid/native/libSkiaSharp.so; \
    test -s /processor/runtimes/$rid/native/libHarfBuzzSharp.so; \
    find /processor/runtimes -type f \( -name 'libSkiaSharp.*' -o -name 'libHarfBuzzSharp.*' \) ! -path "/processor/runtimes/$rid/native/*" -delete

# Debian fixes its FFmpeg, and Ubuntu, which Microsoft's images are built on, only in its paid archive. So .NET is copied
# from those images, and every release installs the newest packages.
FROM debian:trixie-slim@sha256:faa19aad47c2bab02ff384beff2e98af8a452d6a089015a639b502e123d48979 AS media
RUN apt-get update && apt-get install -y --no-install-recommends ca-certificates ffmpeg libicu76 libssl3t64 tzdata \
 && ffmpeg -hide_banner -encoders 2>/dev/null | grep -q libmp3lame \
 && rm -rf /var/lib/apt/lists/* \
 && ln -s /usr/share/dotnet/dotnet /usr/bin/dotnet
ENV DOTNET_RUNNING_IN_CONTAINER=true

FROM media AS processor
COPY --from=mcr.microsoft.com/dotnet/runtime:10.0@sha256:5248d1fe87c7a74753b99db96a1509850cd22329285e614a2b58a21956ab785d /usr/share/dotnet /usr/share/dotnet
ARG VERSION=0.0.0-dev
ARG REVISION=""
LABEL org.opencontainers.image.title="ayrport-processor" \
      org.opencontainers.image.description="Isolated processor of game packages, graphics and music" \
      org.opencontainers.image.source="https://github.com/jagveerllc/ayrport" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
WORKDIR /app
COPY --from=build --link /processor ./
USER 10001
ENTRYPOINT ["dotnet", "Ayrport.Processor.dll"]

FROM media AS local
COPY --from=mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb /usr/share/dotnet /usr/share/dotnet
ENV ASPNETCORE_HTTP_PORTS=8080
WORKDIR /app
COPY --from=build --link /app ./
COPY --from=build --link /processor ./
RUN mkdir data && chown 1654:1654 data
USER 1654
EXPOSE 8080
ENTRYPOINT ["dotnet", "Ayrport.Api.dll"]

FROM mcr.microsoft.com/dotnet/aspnet:10.0@sha256:482bca7e7729e4a3231f67968b91a9ae167943e8d9f1c9b3e8f4ec0216c3afeb AS api
ARG VERSION=0.0.0-dev
ARG REVISION=""
LABEL org.opencontainers.image.title="ayrport-backend" \
      org.opencontainers.image.description="Ayrport API" \
      org.opencontainers.image.source="https://github.com/jagveerllc/ayrport" \
      org.opencontainers.image.licenses="AGPL-3.0-only" \
      org.opencontainers.image.version="${VERSION}" \
      org.opencontainers.image.revision="${REVISION}"
WORKDIR /app
COPY --from=build --link /app ./
RUN mkdir -p /app/data && chown "$APP_UID:$APP_UID" /app/data
USER $APP_UID
EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=60s --retries=3 \
  CMD ["dotnet", "Ayrport.Api.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "Ayrport.Api.dll"]
