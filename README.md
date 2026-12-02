# Xtream TV for Jellyfin

A Jellyfin 12.4+ plugin that brings an Xtream Codes IPTV provider into Jellyfin the way IPTV apps do: categories first, contents loaded when you open them, streams started without the long wait.

**Status:** early. Version 0.2 adds Live TV categories as browsable folders.

## Install

1. In Jellyfin, go to **Dashboard → Plugins → Repositories** and add:

   ```
   https://raw.githubusercontent.com/samstevenson3265-design/jellyfin-xtream-tv/main/manifest.json
   ```

2. Open the **Catalog**, find **Xtream TV** under Live TV, and install it.
3. Restart Jellyfin, then open the plugin's settings and enter your Xtream server address, username and password.

## Developing on the Mac

`bash build.sh` builds the plugin, copies it into Jellyfin's plugins folder and restarts Jellyfin.

## Releasing

1. Set the new `<Version>` in `Jellyfin.Plugin.XtreamTv/Jellyfin.Plugin.XtreamTv.csproj` and write the notes in `release-notes.txt`.
2. On GitHub, go to **Actions → Release → Run workflow**.

GitHub Actions builds the plugin, attaches the zip to a GitHub release and adds the version to `manifest.json`.
