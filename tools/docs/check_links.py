#!/usr/bin/env python3
"""Validate relative Markdown links and #anchors in the repository docs.

Usage: python3 tools/docs/check_links.py [repo_root]
Exit code 1 if any link target or anchor is missing.
"""
from __future__ import annotations

import os
import re
import sys

ROOT = os.path.abspath(sys.argv[1] if len(sys.argv) > 1 else ".")
LINK = re.compile(r"(?<!!)\[[^\]]*\]\(([^)\s]+)\)")
SKIP_DIRS = {".git", "node_modules", "bin", "obj", ".venv"}


def slugify(heading: str) -> str:
    s = heading.strip().lower()
    s = re.sub(r"[^\w\- ]", "", s, flags=re.UNICODE)
    return s.replace(" ", "-")


def prose_lines(path: str):
    """(line number, line) of a Markdown file, outside fenced code blocks."""
    fence = False
    for no, line in enumerate(open(path, encoding="utf-8"), 1):
        if line.startswith("```"):
            fence = not fence
        if not fence:
            yield no, line


def anchors(path: str) -> set:
    found, counts = set(), {}
    for _, line in prose_lines(path):
        m = re.match(r"^#{1,6} (.+)", line)  # no trailing \s*$ after a lazy group: that backtracks
        if m:
            base = slugify(m.group(1).rstrip())
            n = counts.get(base, 0)
            found.add(base if n == 0 else f"{base}-{n}")
            counts[base] = n + 1
    return found


def md_files():
    for d, dirs, files in os.walk(ROOT):
        dirs[:] = [x for x in dirs if x not in SKIP_DIRS]
        for f in files:
            if f.endswith(".md"):
                yield os.path.join(d, f)


def link_targets(line: str) -> list[str]:
    """The relative link targets of a line (inline code ignored; http:, https:, mailto: skipped)."""
    return [target for target in LINK.findall(re.sub(r"`[^`]*`", "", line)) if not re.match(r"^[a-z]+:", target)]


def link_error(path: str, target: str, cache: dict) -> str | None:
    """What is wrong with a link from `path`: a missing file, or a missing heading in a Markdown file."""
    file_part, _, anchor = target.partition("#")
    dest = os.path.normpath(os.path.join(os.path.dirname(path), file_part)) if file_part else path
    if not os.path.exists(dest):
        return f"missing target {target}"
    if not anchor or not dest.endswith(".md"):
        return None
    if dest not in cache:
        cache[dest] = anchors(dest)
    return None if anchor in cache[dest] else f"missing anchor #{anchor} in {os.path.relpath(dest, ROOT)}"


def main() -> int:
    errors, cache = [], {}
    for path in md_files():
        rel = os.path.relpath(path, ROOT)
        for no, line in prose_lines(path):
            errors += [f"{rel}:{no}: {error}" for target in link_targets(line) if (error := link_error(path, target, cache))]
    for e in errors:
        print(e)
    print(f"{len(errors)} broken link(s)")
    return 1 if errors else 0


if __name__ == "__main__":
    sys.exit(main())
