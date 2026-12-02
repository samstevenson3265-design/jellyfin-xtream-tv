#!/bin/bash
# Builds the Xtream TV plugin, installs it into Jellyfin, and restarts Jellyfin.
set -e
cd "$(dirname "$0")"

VERSION="0.1.0.0"

# Find Jellyfin's data folder on this Mac.
if [ -d "$HOME/Library/Application Support/jellyfin" ]; then
  JF_DATA="$HOME/Library/Application Support/jellyfin"
elif [ -d "$HOME/.local/share/jellyfin" ]; then
  JF_DATA="$HOME/.local/share/jellyfin"
else
  echo "❌ Couldn't find Jellyfin's data folder. Tell Claude this message."
  exit 1
fi

PLUGIN_DIR="$JF_DATA/plugins/XtreamTV_$VERSION"

echo "▶ Building..."
dotnet publish Jellyfin.Plugin.XtreamTv/Jellyfin.Plugin.XtreamTv.csproj -c Release -o bin/publish --nologo -v quiet

echo "▶ Installing into: $PLUGIN_DIR"
mkdir -p "$PLUGIN_DIR"
cp bin/publish/Jellyfin.Plugin.XtreamTv.dll "$PLUGIN_DIR/"
cp meta.json "$PLUGIN_DIR/"

echo "▶ Restarting Jellyfin..."
osascript -e 'tell application "Jellyfin" to quit' >/dev/null 2>&1 || true
sleep 4
if open -a Jellyfin >/dev/null 2>&1; then
  echo "✅ Done. Give Jellyfin about 20 seconds to start."
else
  echo "✅ Built and installed. Couldn't restart Jellyfin automatically, so quit and reopen it yourself."
fi
