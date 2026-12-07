#!/usr/bin/env python3
"""Validate that docs/releases/v<version>.md exists and has summary text followed by key bullet points."""

import pathlib
import re
import sys


def validate(path: pathlib.Path) -> None:
    if not path.is_file():
        raise SystemExit(
            f"Missing required release notes file: {path}\n"
            "Add a summary paragraph followed by key bullet points before releasing."
        )

    lines = [line.strip() for line in path.read_text(encoding="utf-8").splitlines()]
    found_summary = False
    found_bullets_after_summary = False

    for line in lines:
        if not line or line.startswith("#") or line.startswith("<!--"):
            continue
        is_bullet = bool(re.match(r"^[-*]\s+\S+", line))
        if not found_summary:
            if is_bullet:
                raise SystemExit(
                    f"Invalid release notes in {path}: summary text must appear before the bullet points."
                )
            found_summary = True
        elif is_bullet:
            found_bullets_after_summary = True

    if not found_summary:
        raise SystemExit(f"Invalid release notes in {path}: missing summary text paragraph.")
    if not found_bullets_after_summary:
        raise SystemExit(f"Invalid release notes in {path}: missing key bullet points after the summary text.")

    print(f"Release notes validated: {path}")


def main() -> None:
    if len(sys.argv) != 2:
        raise SystemExit("Usage: python3 scripts/validate-release-notes.py <version>")
    version = sys.argv[1].lstrip("v")
    repo_root = pathlib.Path(__file__).resolve().parent.parent
    validate(repo_root / "docs" / "releases" / f"v{version}.md")


if __name__ == "__main__":
    main()
