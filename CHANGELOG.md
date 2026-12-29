# Changelog

## 0.1.4.1

- Move the manifest back to main
- Automatically fills in its own URL in the README.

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
