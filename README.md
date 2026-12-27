# StashVFS for Jellyfin

A Shokofin-style virtual file system with Stash as the metadata source. **18+ only.**

> Disclaimer: this is AI slop, created using Claude AI. It has not had an
> independent security review. Use it at your own risk.

**Beta.** Needs Jellyfin 12.4 or newer and Stash 0.27 or newer.

## Install from the plugin repository

1. Dashboard, Plugins, Repositories, add one of:
   - GitHub: `https://raw.githubusercontent.com/OWNER/StashVFS/main/manifest.json`
   - Gitea: `https://GITEA_HOST/OWNER/StashVFS/raw/branch/main/manifest-gitea.json`
2. Catalog, **StashVFS**, Install, then restart Jellyfin.

## Build and install by hand

On Windows:

    powershell -ExecutionPolicy Bypass -File .\build.ps1 -InstallSdk

Elsewhere, with the .NET 10 SDK:

    dotnet publish Jellyfin.Plugin.StashVFS -c Release -o dist

Copy `dist/Jellyfin.Plugin.StashVFS.dll` into `<jellyfin config>/plugins/StashVFS/`
and restart Jellyfin.

## Use

1. Dashboard, Plugins, **StashVFS**: enter the Stash URL and API key,
   press **Test Connection**, then **Save**.
2. Under **Libraries**, pick a Shows or mixed-content library and press
   **Convert and run VFS**. The log below shows each step.

Paths are matched automatically. Videos are never moved or changed. Videos that
Stash does not know are hidden while the VFS is on, and watch history may not
carry over.

To go back, press **Restore original folders**. Uninstalling from the Dashboard
restores every library. **Deleting the plugin folder by hand does not**, so restore first.

## Credits

StashVFS is inspired by these projects. It is not affiliated with or endorsed by them.

- [Shokofin](https://github.com/ShokoAnime/Shokofin): the virtual file system idea for Jellyfin
- [Shoko](https://github.com/ShokoAnime/ShokoServer): the metadata-server approach
- [Stash](https://github.com/stashapp/stash): the library and metadata source
- [Jellyfin.Plugin.Stash](https://github.com/DirtyRacer1337/Jellyfin.Plugin.Stash): the Stash plugin for Jellyfin, by DirtyRacer1337
