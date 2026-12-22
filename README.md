# Dimfall for Jellyfin: the plugin

**Coming. There is nothing to install yet.**

A plugin for [Jellyfin](https://jellyfin.org) by [Dimfall](https://github.com/dimfall/dimfall),
the self-hosted film and series tracker. This page says what it will do; follow the repository
(**Watch → Custom → Releases**) to hear when there is a first version.

## What it is for

**First: the Dimfall theme, there from the first moment.** The
[Dimfall theme](https://github.com/dimfall/dimfall-jellyfin-theme) is custom CSS, and Jellyfin
loads custom CSS late, so you see plain Jellyfin for a moment each time the page loads. The plugin
puts the theme into the page before anything is shown. The plan:

- The theme comes from your own server, fonts included, so it also works offline.
- A settings page in the Jellyfin dashboard to switch it, and its add-ons, on or off.
- Your own custom CSS still wins.
- Jellyfin's files are never changed on disk.

You will not need the Dimfall app for this part.

**Later: Jellyfin and Dimfall working together.** Your Dimfall lists as Jellyfin collections,
linking your account in one step, and what you watch in Dimfall at once instead of within a few
minutes.

Plans can change while it is being built.

## What you can use today

- **The theme:** [one line of custom CSS](https://github.com/dimfall/dimfall-jellyfin-theme#readme).
- **Tracking what you watch:** Dimfall already [connects to Jellyfin](https://dimfall.github.io/dimfall/integrations/jellyfin-emby/),
  without a plugin.

## Ideas

Tell us in the [Dimfall discussions](https://github.com/dimfall/dimfall/discussions).

---

Not affiliated with the Jellyfin project.
