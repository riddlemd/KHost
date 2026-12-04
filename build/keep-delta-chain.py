#!/usr/bin/env python3
"""Keeps the chain of small (delta) updates in a release's Windows update feed.

vpk writes a feed holding only the new release and the one delta from the release before it, so a copy
two or more versions behind finds no chain and has to download the whole package (hundreds of MB) in
one sitting; on a slow venue connection that never finishes. Velopack already applies every delta
newer than the installed version, in order, when the feed lists them; this puts the earlier deltas
back into the new release's feed and attaches their files beside it.

    keep-delta-chain.py --repo owner/name --tag v2.4.0 --previous v2.3.0 [--dry-run]

Run after `vpk upload`. The feed file is uploaded last, so a copy never reads a feed naming a file
that isn't there yet. Needs the GitHub CLI (`gh`) signed in.
"""

import argparse
import json
import subprocess
import sys
import tempfile
from pathlib import Path

FEED = "releases.win.json"

# Velopack falls back to the full package past 10 deltas (MaximumDeltasBeforeFallback), so more is waste.
MAX_DELTAS = 10


def merge(new_feed: dict, previous_feed: dict, max_deltas: int = MAX_DELTAS) -> tuple[dict, list[str]]:
    """The new feed with the previous feed's deltas added, newest kept, and the files that must be
    attached for them. Nothing the new feed already lists is touched."""
    assets = list(new_feed.get("Assets", []))
    have = {a["FileName"] for a in assets}
    carried = [a for a in previous_feed.get("Assets", [])
               if a.get("Type") == "Delta" and a["FileName"] not in have]

    deltas = [a for a in assets if a.get("Type") == "Delta"] + carried
    deltas.sort(key=lambda a: version_key(a["Version"]), reverse=True)
    kept = {a["FileName"] for a in deltas[:max_deltas]}

    merged = [a for a in assets if a.get("Type") != "Delta" or a["FileName"] in kept]
    merged += [a for a in carried if a["FileName"] in kept]
    return {**new_feed, "Assets": merged}, [a["FileName"] for a in carried if a["FileName"] in kept]


def version_key(version: str) -> tuple:
    core = version.split("-", 1)[0].split("+", 1)[0]
    return tuple(int(p) if p.isdigit() else 0 for p in core.split("."))


def gh(*args: str) -> None:
    subprocess.run(["gh", *args], check=True)


def main() -> int:
    parser = argparse.ArgumentParser(description="Keeps the chain of small (delta) updates in a release's Windows update feed.")
    parser.add_argument("--repo", required=True)
    parser.add_argument("--tag", required=True, help="the release just published")
    parser.add_argument("--previous", required=True, help="the release before it")
    parser.add_argument("--dry-run", action="store_true", help="show the merged feed, upload nothing")
    args = parser.parse_args()

    with tempfile.TemporaryDirectory() as work:
        work = Path(work)
        for tag, name in ((args.tag, "new.json"), (args.previous, "previous.json")):
            gh("release", "download", tag, "--repo", args.repo, "--pattern", FEED, "--output", str(work / name))

        merged, carried = merge(json.loads((work / "new.json").read_text()),
                                json.loads((work / "previous.json").read_text()))
        print(f"Carrying {len(carried)} delta(s) from {args.previous}: {', '.join(carried) or 'none'}")
        if args.dry_run or not carried:
            print(json.dumps(merged, indent=2))
            return 0

        for name in carried:
            gh("release", "download", args.previous, "--repo", args.repo, "--pattern", name, "--dir", str(work))
            gh("release", "upload", args.tag, "--repo", args.repo, "--clobber", str(work / name))

        # Last, so no copy reads a feed naming a file that isn't attached yet.
        (work / FEED).write_text(json.dumps(merged, indent=2))
        gh("release", "upload", args.tag, "--repo", args.repo, "--clobber", str(work / FEED))
    return 0


if __name__ == "__main__":
    sys.exit(main())
