<div align="center">

<picture>
  <source media="(prefers-color-scheme: dark)" srcset="docs/images/dimfall-mark.svg">
  <img src="docs/images/dimfall-mark-light.svg" alt="Dimfall logo" width="96" height="96">
</picture>

# Dimfall for Jellyfin

**Watch in Jellyfin, and Dimfall knows.**

The plugin that connects [Jellyfin](https://jellyfin.org) to
[Dimfall](https://github.com/dimfall/dimfall), the self-hosted film and series tracker.

[![CI](https://github.com/dimfall/dimfall-jellyfin-plugin/actions/workflows/ci.yml/badge.svg?branch=main)](https://github.com/dimfall/dimfall-jellyfin-plugin/actions/workflows/ci.yml)
[![Jellyfin 10.11 and 12](https://img.shields.io/badge/jellyfin-10.11%20%7C%2012-00a4dc?logo=jellyfin&logoColor=white)](#versions)
[![License: GPL-3.0](https://img.shields.io/badge/license-GPL--3.0-blue)](LICENSE)

[Install](#install) ·
[What it does](#what-it-does) ·
[How it works](#how-it-works) ·
[Without the plugin](#without-the-plugin) ·
[Contributing](CONTRIBUTING.md) ·
[Discussions](https://github.com/dimfall/dimfall/discussions)

</div>

## Install

You need Jellyfin 10.11 or 12, and a Dimfall that shows **Dimfall plugin** on your server's card
under **Settings → Media servers**.

1. In Jellyfin, open **Dashboard → Plugins → Manage repositories** and add:

   ```text
   https://dimfall.github.io/dimfall-jellyfin-plugin/manifest.json
   ```

2. Choose **Dimfall** in the list of plugins, install it, and restart Jellyfin.
3. In Dimfall, an admin opens **Settings → Media servers** and chooses **Make a code**.
4. In Jellyfin, open **Dashboard → Plugins → Dimfall** and enter Dimfall's address and the code. A
   code works once, for ten minutes.
5. Everyone links their own Jellyfin account in Dimfall, if they had not yet.

Jellyfin keeps the plugin up to date by itself. To install it by hand, take the zip for your
Jellyfin from the [releases](https://github.com/dimfall/dimfall-jellyfin-plugin/releases) and see
[CONTRIBUTING.md](CONTRIBUTING.md#try-it-on-a-real-jellyfin).

## What it does

| | |
| --- | --- |
| **What you watch, within seconds** | Finish an episode and it is in Dimfall, with its own date. |
| **Only what you really watched** | Stopped halfway, or the app vanished? That does not count, also when Jellyfin marks it as played. |
| **Connected with one code** | No API key to make and no webhook to set up. |
| **Nothing lost** | While Dimfall is away, what you watched waits on disk (up to 10,000 events). |

**Planned next**

- Mark a title as a favourite in Jellyfin, and it is on your Dimfall watchlist.
- Watched with someone? Dimfall can suggest it to both of you.
- Up Next as a playlist in Jellyfin: the next episode of every series you follow.
- Your Dimfall lists in Jellyfin, with what your server has.
- As an extra, the [Dimfall theme](https://github.com/dimfall/dimfall-jellyfin-theme) from the first
  moment. As custom CSS it loads late, so plain Jellyfin shows briefly. This part will work without
  the Dimfall app.

Plans can change while it is being built. Ideas are welcome in the
[discussions](https://github.com/dimfall/dimfall/discussions).

## How it works

The plugin talks only to the Dimfall server you enter. It reports what linked people play and mark
as played; for anyone else on your Jellyfin it sends nothing. If Dimfall is down or something goes
wrong, Jellyfin goes on as usual.

<p align="center">
  <img src="docs/images/settings.png" width="720" alt="The Dimfall settings page on a Jellyfin server called Living room: connected to Dimfall, with fields for Dimfall's address, a pairing code and Jellyfin's address, and buttons to connect or disconnect.">
</p>

## Versions

| Jellyfin | Status |
| --- | --- |
| 12.x | Tested on 12.4 |
| 10.11.x | Tested on 10.11.11 |

Older versions are not supported.

## Without the plugin

Dimfall does not need it. It already
[connects to Jellyfin](https://dimfall.github.io/dimfall/integrations/jellyfin-emby/): your history,
new viewings every few minutes, and your marks written back if you like.

## License

[GNU General Public License v3.0](LICENSE) only, like the Jellyfin packages a plugin builds on. The
Dimfall theme is under the MIT license.

> **Not an official Jellyfin project.** This plugin is made by the Dimfall project and is not
> affiliated with or endorsed by Jellyfin. Jellyfin is a trademark of its owners.
