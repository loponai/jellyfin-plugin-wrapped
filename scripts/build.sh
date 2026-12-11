#!/usr/bin/env bash
# Builds the plugin for Jellyfin 12.x (net10.0) and 10.11 (net9.0) inside the official .NET SDK image.
# Output: artifacts/wrapped_<abi>.zip and artifacts/<tfm>/Jellyfin.Plugin.Wrapped.dll
set -euo pipefail
cd "$(dirname "$0")/.."
SDK_IMAGE="${SDK_IMAGE:-mcr.microsoft.com/dotnet/sdk:10.0}"
VERSION="${VERSION:-1.0.0.0}"
mkdir -p artifacts
docker run --rm -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -e DOTNET_NOLOGO=1 -e NUGET_PACKAGES=/nuget \
  -v "$PWD":/src -w /src -v jfw-nuget:/nuget "$SDK_IMAGE" sh -c "
  trap 'chown -R $(id -u):$(id -g) /src/artifacts /src/Jellyfin.Plugin.Wrapped/bin /src/Jellyfin.Plugin.Wrapped/obj 2>/dev/null' EXIT
  set -e
  for tfm in net10.0 net9.0; do
    dotnet publish Jellyfin.Plugin.Wrapped/Jellyfin.Plugin.Wrapped.csproj -c Release -f \$tfm \
      -p:Version=$VERSION -p:AssemblyVersion=$VERSION -p:FileVersion=$VERSION \
      -o artifacts/\$tfm -v minimal
  done
"
for tfm in net10.0 net9.0; do
  ls -la "artifacts/$tfm"
done
