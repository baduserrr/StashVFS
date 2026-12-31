# Changelog

## 0.1.4.9

- Adding repository manifest for older Jellyfin Version.

## 0.1.4.8

- Still fixing the Actions.

## 0.1.4.7

- Fix Workflow

## 0.1.4.6

- Actions runs are titled with the version, for example "Release v0.1.4.6".
- Removed the portrait posters option for single scenes. Their poster is the scene screenshot again.

## 0.1.4.5

- Artists in converted libraries take details and pictures only from Stash, and are locked to it.
- Fixed artist pictures disappearing on refresh, and not updating after a change in Stash.
- TMDb and other links are removed from those artists.
- Changed Stash data now shows after a scheduled sync, without a manual refresh.
- The repository URL is written into README.md on each server again.
- GitHub and Gitea each keep their own `manifest.json` with their own links. `manifest-gitea.json` is no longer used.

## 0.1.4.4

- Fixed random pictures on artist pages: only the Stash profile picture is offered, and a replaced picture is put back.
- "Refresh Stash metadata" is controlled only by its scheduled task: remove the trigger to stop it, or run it by hand.
- Credits and third-party licence notices.

## 0.1.4.3

- Builds for Jellyfin 10.10, 10.11 and 12.x.
- Artist pictures and details come only from Stash; other artist providers can be switched off and restored.
- New "Refresh Stash metadata" scheduled task, with a daily switch and a button.
- Image requests that do not return an image are reported instead of saved.
- Linux build script.

## 0.1.4.0

- "StashVFS" appears under a library's metadata downloaders.
- Refresh metadata pulls the latest from Stash, images included, without a manual sync.
- Artist details are tidier: "Female" instead of "FEMALE", country names, gender as a tag, rating and website.
- Scene directors are included.
- Releases are built and published by GitHub Actions and Gitea Actions.
- Gitea releases get the zip and manifest, using a saved password or token.

## 0.1.3.2

- Artist pages are filled from Stash: details, birthdate, country, tags and measurements.
- Artist and studio images come from Stash, with extra pictures to choose from.
- Converted libraries no longer use online metadata; restoring puts the old settings back.
- New settings page with Libraries, Settings and Log tabs.
- Option for portrait posters on single scenes.
- Each build starts from clean bin and obj folders.

## 0.1.3.1

- No plugin changes. The release script attaches the zip to the Releases page and accepts four-number versions.

## 0.1.3

- Fixed "Convert and run VFS": the settings script moved to its own file, so Jellyfin no longer rewrites it.
- A Stash URL ending in /graphql is accepted.
- The build stops if script code returns to the settings page.

## 0.1.2

- First published version: convert and restore libraries, series from Stash groups, settings page and log.
