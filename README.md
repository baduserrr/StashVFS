# StashVFS for Jellyfin

Turns a Jellyfin library into a series library built from [Stash](https://github.com/stashapp/stash),
in the style of Shokofin. **18+ only. Beta.** Needs Jellyfin 12.4+ and Stash 0.27+.

> Disclaimer: this is AI slop, created using Claude AI. It has not had an
> independent security review. Use it at your own risk.

## Features

- Stash groups become series; other scenes become one-episode series
- Titles, plots, tags, studios, artists and images from Stash
- One click to convert a library, one click to restore it
- Video files are never moved or changed

## Install

1. Jellyfin Dashboard, Plugins, Repositories, add the URL for the server you use:
   - GitHub: `https://raw.githubusercontent.com/<owner>/<repo>/manifest/manifest.json`
   - Gitea: `https://<host>/<owner>/<repo>/raw/branch/manifest/manifest.json`

   Each release page shows the exact URL, and so does the README on the `manifest` branch.
2. Catalog, **StashVFS**, Install, then restart Jellyfin.

## Use

1. StashVFS, **Settings**: Stash URL and API key, **Test connection**, **Save settings**.
2. **Libraries**: press **Convert to VFS** on a Shows or mixed-content library.
3. Dashboard, Scheduled Tasks, run **Refresh People** to fill the artist pages.

Videos that Stash does not know are hidden while converted, and watch history may not
carry over. **Restore library** undoes it. Uninstalling from the Dashboard restores
everything; deleting the plugin folder by hand does not.

See [CHANGELOG.md](CHANGELOG.md) for what changed.

## Thank you

- [Shokofin](https://github.com/ShokoAnime/Shokofin) and [Shoko](https://github.com/ShokoAnime/ShokoServer), for the virtual file system idea
- [Stash](https://github.com/stashapp/stash), the library and metadata source
- [Jellyfin.Plugin.Stash](https://github.com/DirtyRacer1337/Jellyfin.Plugin.Stash) by DirtyRacer1337

StashVFS is not affiliated with or endorsed by these projects. MIT licence.
