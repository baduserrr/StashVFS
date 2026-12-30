#!/usr/bin/env bash
# Build StashVFS on Linux or macOS: ./build.sh [12|10.11|10.10]   (needs curl; downloads .NET 10 if missing)
set -euo pipefail
cd "$(dirname "$0")"
line="${1:-12}"
case "$line" in
  12) version=12.0.0 ;;
  10.11) version=10.11.0 ;;
  10.10) version=10.10.0 ;;
  *) echo "Use 12, 10.11 or 10.10" >&2; exit 1 ;;
esac
dotnet=dotnet
if ! { command -v dotnet >/dev/null && dotnet --list-sdks | grep -q '^10\.'; }; then
  dotnet="$PWD/.dotnet/dotnet"
  [ -x "$dotnet" ] || curl -sSfL https://dot.net/v1/dotnet-install.sh | bash -s -- --channel 10.0 --install-dir "$PWD/.dotnet"
fi
rm -rf Jellyfin.Plugin.StashVFS/bin Jellyfin.Plugin.StashVFS/obj dist
"$dotnet" publish Jellyfin.Plugin.StashVFS -c Release -p:JellyfinVersion="$version" -o dist
echo "Built dist/Jellyfin.Plugin.StashVFS.dll for Jellyfin $line"
