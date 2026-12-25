# ClipStudio Cloud - container image (ASP.NET Core .NET 10 + FFmpeg/ffprobe).
# Build from the repository root:
#   docker build -f server/deploy/Dockerfile -t clipstudio-cloud:0.1.0 .

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore with project files only (better layer caching).
COPY shared/ClipStudio.Library/ClipStudio.Library.csproj shared/ClipStudio.Library/
COPY server/ClipStudio.Cloud/ClipStudio.Cloud.csproj server/ClipStudio.Cloud/
RUN dotnet restore server/ClipStudio.Cloud/ClipStudio.Cloud.csproj

COPY shared/ shared/
COPY server/ClipStudio.Cloud/ server/ClipStudio.Cloud/
RUN dotnet publish server/ClipStudio.Cloud/ClipStudio.Cloud.csproj -c Release -o /out --no-restore /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
# ffmpeg provides ffmpeg + ffprobe; curl is used by the container healthcheck.
RUN apt-get update \
    && apt-get install -y --no-install-recommends ffmpeg curl ca-certificates tzdata \
    && rm -rf /var/lib/apt/lists/*

WORKDIR /app
COPY --from=build /out ./

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    CLIPSTUDIO__DATA_CLIPS=/data/clips \
    CLIPSTUDIO__DATA_APP=/data/app

EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD curl -fsS http://127.0.0.1:8080/api/v1/health || exit 1

ENTRYPOINT ["dotnet", "ClipStudio.Cloud.dll"]
