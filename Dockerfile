# OPS-01: node builds the UI, the SDK publishes for the target arch (cross-compiled, no emulation), the runtime image runs it.
FROM --platform=$BUILDPLATFORM node:22-alpine AS ui
WORKDIR /src/ui
COPY ui/package.json ui/package-lock.json ./
RUN npm ci
COPY ui/ ./
RUN npm run build

FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG TARGETARCH
WORKDIR /src
COPY global.json Directory.Build.props ./
COPY src/RnHuntarr/RnHuntarr.csproj src/RnHuntarr/
RUN dotnet restore src/RnHuntarr -a $TARGETARCH
COPY src/ src/
COPY --from=ui /src/src/RnHuntarr/wwwroot src/RnHuntarr/wwwroot
RUN dotnet publish src/RnHuntarr -c Release -a $TARGETARCH --no-restore -o /app

# The aspnet image ships tzdata and ICU; setpriv (util-linux) drops privileges in the entrypoint.
FROM mcr.microsoft.com/dotnet/aspnet:10.0
# ENC-01: ffmpeg/ffprobe re-encode Lidarr track files (Ubuntu's build has LAME, Opus, Vorbis, FLAC and AAC).
# SUBS-09: mkvtoolnix's mkvmerge takes subtitle tracks out of .mkv files.
# VENC-02: HandBrakeCLI encodes Sonarr and Radarr files, with its built-in presets. VENC-13: Ubuntu's build can use NVIDIA NVENC
# (the driver comes from the host, via the NVIDIA runtime) and Intel Quick Sync (its runtime is added here on amd64, the only
# platform Intel ships it for); a GPU is only used when passed to the container.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg handbrake-cli mkvtoolnix \
    && if [ "$(dpkg --print-architecture)" = amd64 ]; then \
        apt-get install -y --no-install-recommends intel-media-va-driver libvpl2 libmfx-gen1.2; fi \
    && rm -rf /var/lib/apt/lists/*
ENV NVIDIA_DRIVER_CAPABILITIES=compute,video,utility \
    PORT=9705 \
    CONFIG_DIR=/config \
    ASPNETCORE_HTTP_PORTS= \
    PUID=1000 \
    PGID=1000
WORKDIR /app
COPY --from=build /app ./
COPY --chmod=755 docker/entrypoint.sh /entrypoint.sh
VOLUME /config
EXPOSE 9705
# No curl in the image: bash's /dev/tcp is enough for GET /ping.
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD ["bash", "-c", "exec 3<>/dev/tcp/127.0.0.1/${PORT} && printf 'GET /ping HTTP/1.0\\r\\n\\r\\n' >&3 && grep -q '\"OK\"' <&3"]
ENTRYPOINT ["/entrypoint.sh"]
CMD ["dotnet", "/app/RnHuntarr.dll"]
