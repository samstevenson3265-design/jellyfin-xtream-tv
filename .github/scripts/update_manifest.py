"""Adds a released version to manifest.json (the Jellyfin plugin repository file)."""

import argparse
import json
from datetime import datetime, timezone
from pathlib import Path

PLUGIN_GUID = "26062f56-bb61-4652-9205-cf24eb04dc1b"


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--version", required=True)
    parser.add_argument("--target-abi", required=True)
    parser.add_argument("--source-url", required=True)
    parser.add_argument("--checksum", required=True)
    parser.add_argument("--changelog-file", required=True)
    parser.add_argument("--manifest", default="manifest.json")
    args = parser.parse_args()

    manifest_path = Path(args.manifest)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8"))

    plugin = next((p for p in manifest if p.get("guid") == PLUGIN_GUID), None)
    if plugin is None:
        raise SystemExit(f"No plugin with guid {PLUGIN_GUID} in {manifest_path}")

    entry = {
        "version": args.version,
        "changelog": Path(args.changelog_file).read_text(encoding="utf-8").strip(),
        "targetAbi": args.target_abi,
        "sourceUrl": args.source_url,
        "checksum": args.checksum,
        "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
    }

    # Replace an existing entry for the same version, newest first.
    versions = [v for v in plugin.get("versions", []) if v.get("version") != args.version]
    versions.insert(0, entry)
    plugin["versions"] = versions

    manifest_path.write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    print(f"Added {args.version} to {manifest_path}")


if __name__ == "__main__":
    main()
