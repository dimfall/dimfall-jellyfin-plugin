#!/bin/sh
# Builds the plugin for both Jellyfin series into artifacts/: a folder per series with the DLL and
# its meta.json, and a zip of each. Needs the .NET 10 SDK and, for the zips, zip.
set -eu
cd "$(dirname "$0")/.."

project=src/Jellyfin.Plugin.Dimfall
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' $project/Jellyfin.Plugin.Dimfall.csproj)
rm -rf artifacts

# framework, Jellyfin series, lowest server it loads on
for build in "net9.0 10.11 10.11.0.0" "net10.0 12 12.0.0.0"; do
  set -- $build
  out=artifacts/jellyfin-$2
  dotnet publish $project -c Release -f "$1" -o "$out/publish"
  cp "$out/publish/Jellyfin.Plugin.Dimfall.dll" "$out/"
  rm -rf "$out/publish"
  cat >"$out/meta.json" <<JSON
{
  "guid": "a9bc4e82-a0b2-4ccc-8f38-37c7a6d3c31e",
  "name": "Dimfall",
  "description": "Sends what linked people watch to your Dimfall.",
  "overview": "Connects Jellyfin and Dimfall",
  "category": "General",
  "owner": "dimfall",
  "version": "$version.0",
  "targetAbi": "$3",
  "status": "Active",
  "autoUpdate": false,
  "assemblies": []
}
JSON
  if command -v zip >/dev/null; then
    (cd "$out" && zip -q "../dimfall_${version}_jellyfin-$2.zip" Jellyfin.Plugin.Dimfall.dll meta.json)
  fi
done
