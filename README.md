# StashVFS for Jellyfin

## With huge thanks to Shokofin

**StashVFS is built on the work of [Shokofin](https://github.com/ShokoAnime/Shokofin) by the
[ShokoAnime](https://github.com/ShokoAnime) team, and includes code adapted from its source.**
The virtual file system, the way libraries are handled and the settings page all come from
studying and following their code. This plugin would not exist without it. Thank you, sincerely,
to every Shokofin contributor. If you watch anime, go and use their plugin and support the project.

Equal thanks to **[DirtyRacer1337](https://github.com/DirtyRacer1337)** for
[Jellyfin.Plugin.Stash](https://github.com/DirtyRacer1337/Jellyfin.Plugin.Stash), whose source showed
how Jellyfin and Stash talk to each other, and to the teams behind
[Shoko](https://github.com/ShokoAnime/ShokoServer) and [Stash](https://github.com/stashapp/stash).

Their licences are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md). StashVFS is not an
official part of, or endorsed by, any of these projects.

---

Turns a Jellyfin library into a series library built from Stash. **18+ only. Beta.**
Builds for Jellyfin 10.10, 10.11 and 12.x. Needs Stash 0.27.0 or newer (the release that added groups).

> Disclaimer: this is AI slop, created using Claude AI. It has not had an
> independent security review. Use it at your own risk.

## Features

- Stash groups become series; other scenes become one-episode series
- Titles, plots, tags, studios, artists and images from Stash
- One click to convert a library, one click to restore it
- Video files are never moved or changed

## Install

1. Jellyfin Dashboard, Plugins, Repositories, add this URL:

<!-- repo-url -->

    https://git.sangserver.com/baduserrr/StashVFS/raw/branch/main/manifest-gitea.json

<!-- /repo-url -->

2. Catalog, **StashVFS**, Install, then restart Jellyfin.

## Build it yourself

Windows: `powershell -ExecutionPolicy Bypass -File .\build.ps1 -InstallSdk -Jellyfin 12`
Linux or macOS: `bash build.sh 12`

Use `10.11` or `10.10` for older servers. Copy `dist/Jellyfin.Plugin.StashVFS.dll` into
`<jellyfin config>/plugins/StashVFS/` and restart.

## Use

1. StashVFS, **Settings**: Stash URL and API key, **Test connection**, **Save settings**.
2. **Libraries**: press **Convert to VFS** on a Shows or mixed-content library.
3. Dashboard, Scheduled Tasks, run **Refresh People** to fill the artist pages.

Videos that Stash does not know are hidden while converted, and watch history may not
carry over. **Restore library** undoes it. Uninstalling from the Dashboard restores
everything; deleting the plugin folder by hand does not.

See [CHANGELOG.md](CHANGELOG.md) for what changed.

MIT licence.
