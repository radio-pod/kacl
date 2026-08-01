FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS base
# NAudio.Lame.CrossPlatform P/Invokes into native libmp3lame for MP3 encoding
# (everything else — decode, resample, crossfade — is pure managed NAudio/
# NLayer, no native dep). Must be present before dropping to APP_UID below.
# ffmpeg (for ffprobe) is used by FfprobeAudioProbeService to get each
# track's real duration — AudioMixEngine schedules crossfades purely off
# that duration, not off decoder EOF, so a missing ffprobe silently falls
# back to a flat DefaultTrackDurationSeconds for every track and crossfades
# at the wrong point for anything that isn't that exact length.
RUN apt-get update \
  && apt-get install -y --no-install-recommends libmp3lame0 ffmpeg \
  && rm -rf /var/lib/apt/lists/*
USER $APP_UID
WORKDIR /app
EXPOSE 8080

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG BUILD_CONFIGURATION=Release
WORKDIR /src
COPY ["kacl.csproj", "./"]
RUN dotnet restore "kacl.csproj"
COPY . .
WORKDIR "/src/"
RUN dotnet build "./kacl.csproj" -c $BUILD_CONFIGURATION -o /app/build

FROM build AS publish
ARG BUILD_CONFIGURATION=Release
RUN dotnet publish "./kacl.csproj" -c $BUILD_CONFIGURATION -o /app/publish /p:UseAppHost=false

FROM base AS final
WORKDIR /app
COPY --from=publish /app/publish .
ENV ASPNETCORE_URLS=http://+:8080
ENTRYPOINT ["dotnet", "kacl.dll"]
