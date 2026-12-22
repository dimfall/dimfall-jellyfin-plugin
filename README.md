# Dimfall for Jellyfin: the plugin

**Coming. There is nothing to install yet.** To build it yourself, see [CONTRIBUTING.md](CONTRIBUTING.md).

A plugin that lets [Jellyfin](https://jellyfin.org) and
[Dimfall](https://github.com/dimfall/dimfall), the self-hosted film and series tracker, do more
together. This page says what we plan; follow the repository (**Watch → Custom → Releases**) to
hear when there is a first version.

## What it is for

**From Jellyfin to Dimfall**

- What you watch is in Dimfall within seconds, each viewing with its own date.
- Connecting with one code, without API keys or webhooks to set up.
- Mark a title as a favourite in Jellyfin, and it is on your Dimfall watchlist.
- Watched with someone? Dimfall can suggest it to both of you.

**From Dimfall to Jellyfin**

- Up Next as a playlist in Jellyfin: the next episode of every series you follow.
- Your Dimfall lists in Jellyfin, with what your server has.

**An extra: the Dimfall theme, there from the first moment.** The
[Dimfall theme](https://github.com/dimfall/dimfall-jellyfin-theme) is custom CSS, which Jellyfin
loads late, so plain Jellyfin shows for a moment. The plugin can put it in the page from the start.
This part works without the Dimfall app.

The first version connects the two and syncs at once; the rest follows step by step. Plans can
change while it is being built. It will be for Jellyfin 10.11 and later.

## What you can use today

Dimfall does not need the plugin:

- It already [connects to Jellyfin](https://dimfall.github.io/dimfall/integrations/jellyfin-emby/):
  your history, new viewings every few minutes, and your marks written back if you like.
- The theme is [one line of custom CSS](https://github.com/dimfall/dimfall-jellyfin-theme#readme).

## Ideas

Tell us in the [Dimfall discussions](https://github.com/dimfall/dimfall/discussions).

## License

[GNU General Public License v3.0](LICENSE) only, like the Jellyfin packages a plugin builds on. The
Dimfall theme it can load is under the MIT license.

---

Not affiliated with the Jellyfin project.
