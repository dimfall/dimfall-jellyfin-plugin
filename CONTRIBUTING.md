# Contributing

## Build and test

You need the .NET 10 SDK; it builds both versions of the plugin.

```sh
dotnet test tests/Jellyfin.Plugin.Dimfall.Tests   # the logic, no Jellyfin needed
scripts/package.sh                                # artifacts/jellyfin-10.11 and artifacts/jellyfin-12
```

Without the SDK, run the same commands in the `mcr.microsoft.com/dotnet/sdk:10.0` image.

## Try it on a real Jellyfin

`tests/e2e/run.sh` starts a throwaway Jellyfin and a small fake of Dimfall in Docker, without
internet and without published ports, plays on it the way apps do and checks what arrives. It takes
about twenty minutes, mostly waiting for Jellyfin to give up on an app that vanished.

```sh
tests/e2e/run.sh 10.11.11 artifacts/jellyfin-10.11
tests/e2e/run.sh 12.4 artifacts/jellyfin-12
```

`tests/e2e/install.sh` installs the plugin on Jellyfin 10.11 from a plugin repository, the way people
do, connects it, and updates Jellyfin to 12. The build for 12 has to follow by itself and stay
connected. That takes a few minutes.

To install a build by hand, copy the DLL and `meta.json` into `plugins/Dimfall_0.1.0.0/` of your
Jellyfin data folder and restart Jellyfin.

## How the code is laid out

- `src/Jellyfin.Plugin.Dimfall/Core` is the logic. It knows nothing of Jellyfin, so it can be tested
  without a server; the test project compiles it on its own.
- The files beside it connect that logic to Jellyfin: events, the settings page and its calls.
- Only our own DLL ships. Packages Jellyfin already has are referenced, never copied.

## Releases

1. Set the version in `Jellyfin.Plugin.Dimfall.csproj` and describe it in `CHANGELOG.md`.
2. Run the workflow **Prepare release** on `main`: it tests, packages and drafts the release.
3. Read the draft and publish it. The workflow **Plugin repository** then writes the
   `manifest.json` Jellyfin reads, from all published releases, and puts it on GitHub Pages.

## Pull requests

Sign off your commits (`git commit -s`), which certifies the
[Developer Certificate of Origin](https://developercertificate.org). Keep comments short and plain.
