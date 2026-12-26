#!/bin/sh
# Builds the plugin for both Jellyfin series into artifacts/: a folder per series with the DLL, its
# meta.json and the logo, and a zip of each. Needs the .NET 10 SDK and, for the zips, zip.
set -eu
cd "$(dirname "$0")/.."

project=src/Jellyfin.Plugin.Dimfall
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' $project/Jellyfin.Plugin.Dimfall.csproj)
rm -rf artifacts

# "autoUpdate" has to be true in meta.json: Jellyfin keeps what the zip says.
# framework, Jellyfin series, lowest server it loads on, last part of the version.
# Jellyfin installs the highest version that fits the server. The one for 12 is higher, so whoever
# updates Jellyfin from 10.11 to 12 gets the right build as an update.
for build in "net9.0 10.11 10.11.0.0 0" "net10.0 12 12.0.0.0 1"; do
  set -- $build
  out=artifacts/jellyfin-$2
  # Jellyfin shows and removes a plugin by the DLL's own version, so it is the same number.
  dotnet publish $project -c Release -f "$1" -o "$out/publish" -p:AssemblyVersion="$version.$4"
  cp "$out/publish/Jellyfin.Plugin.Dimfall.dll" "$out/"
  rm -rf "$out/publish"
  # In the package too, so the dashboard has a picture when the plugin was not installed from a
  # repository, or the server cannot reach GitHub.
  cp docs/images/logo.png "$out/"
  cat >"$out/meta.json" <<JSON
{
  "guid": "a9bc4e82-a0b2-4ccc-8f38-37c7a6d3c31e",
  "name": "Dimfall",
  "description": "Sends what linked people watch to your Dimfall.",
  "overview": "Connects Jellyfin and Dimfall",
  "category": "General",
  "owner": "dimfall",
  "version": "$version.$4",
  "targetAbi": "$3",
  "status": "Active",
  "autoUpdate": true,
  "imagePath": "logo.png",
  "assemblies": []
}
JSON
  if command -v zip >/dev/null; then
    (cd "$out" && zip -q "../dimfall_${version}_jellyfin-$2.zip" Jellyfin.Plugin.Dimfall.dll meta.json logo.png)
  fi
done
