#!/usr/bin/env python3
"""Guard against committing private infrastructure, domains or secrets.

Private terms are NOT part of this repository. They live in an untracked file:
    scripts/private_terms.local.txt   (one term per line, case-insensitive, '#' = comment)

Usage:
    python scripts/check_private_data.py             # scan tracked files in the working tree
    python scripts/check_private_data.py --staged    # scan staged content (used by .githooks/pre-commit)
    python scripts/check_private_data.py --history   # scan every commit in the history

Exit code 1 if anything was found. Enable the hook once per clone:
    git config core.hooksPath .githooks
"""
import argparse
import os
import re
import subprocess
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
TERMS_FILE = os.path.join(ROOT, "scripts", "private_terms.local.txt")

# Generic secret patterns that are blocked regardless of the local term list.
GENERIC_PATTERNS = [
    ("private key", re.compile(r"-----BEGIN [A-Z ]*PRIVATE KEY-----")),
    ("GitHub token", re.compile(r"\bgh[pousr]_[A-Za-z0-9]{30,}\b")),
    ("GitHub fine-grained token", re.compile(r"\bgithub_pat_[A-Za-z0-9_]{20,}\b")),
    ("AWS access key", re.compile(r"\bAKIA[0-9A-Z]{16}\b")),
    ("Slack token", re.compile(r"\bxox[baprs]-[A-Za-z0-9-]{10,}\b")),
]

SKIP_EXT = {".png", ".jpg", ".jpeg", ".gif", ".ico", ".exe", ".dll", ".pdb", ".zip", ".gz", ".mkv", ".mp4", ".wav", ".mp3", ".woff", ".woff2", ".ttf"}


def load_terms():
    terms = []
    if os.path.isfile(TERMS_FILE):
        with open(TERMS_FILE, "r", encoding="utf-8", errors="ignore") as f:
            for line in f:
                t = line.strip()
                if not t or t.startswith("#"):
                    continue
                terms.append(t.lower())
    return terms


def git(*args, text=True):
    # Always decode git output as UTF-8 (Windows pipes would otherwise fall back to cp1252 and crash on umlauts).
    if text:
        return subprocess.run(["git", "-C", ROOT, *args], capture_output=True, text=True, encoding="utf-8", errors="replace")
    return subprocess.run(["git", "-C", ROOT, *args], capture_output=True)


def scan_text(label, text, terms):
    hits = []
    low = text.lower()
    for term in terms:
        pos = low.find(term)
        while pos != -1:
            # Secret terms: never print the term itself, only a masked hint.
            line_no = low.count("\n", 0, pos) + 1
            hits.append((label, line_no, "private term (from private_terms.local.txt)"))
            pos = low.find(term, pos + len(term))
            if len(hits) > 200:
                return hits
    for name, rx in GENERIC_PATTERNS:
        for m in rx.finditer(text):
            line_no = text.count("\n", 0, m.start()) + 1
            hits.append((label, line_no, name))
    return hits


def is_binary(path, data=None):
    if os.path.splitext(path)[1].lower() in SKIP_EXT:
        return True
    if data is None:
        try:
            with open(os.path.join(ROOT, path), "rb") as f:
                data = f.read(4096)
        except OSError:
            return True
    return b"\x00" in data


def scan_working_tree(terms):
    r = git("ls-files", "-z")
    files = [p for p in r.stdout.split("\0") if p]
    hits = []
    for p in files:
        full = os.path.join(ROOT, p)
        if not os.path.isfile(full) or is_binary(p):
            continue
        try:
            with open(full, "rb") as f:
                data = f.read()
        except OSError:
            continue
        hits += scan_text(p, data.decode("utf-8", errors="ignore"), terms)
    return hits


def scan_staged(terms):
    r = git("diff", "--cached", "--name-only", "--diff-filter=ACM", "-z")
    files = [p for p in r.stdout.split("\0") if p]
    hits = []
    for p in files:
        blob = git("show", f":{p}", text=False)
        if blob.returncode != 0 or is_binary(p, blob.stdout[:4096]):
            continue
        hits += scan_text(p + " (staged)", blob.stdout.decode("utf-8", errors="ignore"), terms)
    return hits


def scan_history(terms):
    # Full patch stream, annotated with commit ids. Small repos only - fine for this project.
    r = git("log", "--all", "-p", "--no-color", "--format=@@@%h %s")
    hits = []
    commit = "?"
    current_file = "?"
    for line in r.stdout.splitlines():
        if line.startswith("@@@"):
            commit = line[3:].split(" ", 1)[0]
            continue
        if line.startswith("+++ b/"):
            current_file = line[6:]
            continue
        if line.startswith(("--- ", "diff --git", "index ", "@@ ")):
            continue
        found = scan_text(current_file, line, terms)
        for _, line_no, why in found:
            hits.append((f"commit {commit} · {current_file} (diff line {line_no})", 0, why))
            if len(hits) > 200:
                return hits
    return hits


def main():
    ap = argparse.ArgumentParser(description="Block private infrastructure terms / secrets from being committed.")
    g = ap.add_mutually_exclusive_group()
    g.add_argument("--staged", action="store_true", help="scan staged content (pre-commit hook)")
    g.add_argument("--history", action="store_true", help="scan all commits")
    args = ap.parse_args()

    terms = load_terms()
    if not terms and not args.staged:
        print("check_private_data: scripts/private_terms.local.txt not found - only generic secret patterns are checked.", file=sys.stderr)

    if args.staged:
        hits = scan_staged(terms)
        scope = "staged changes"
    elif args.history:
        hits = scan_history(terms)
        scope = "git history"
    else:
        hits = scan_working_tree(terms)
        scope = "tracked files"

    if hits:
        print(f"BLOCKED: private terms or secrets found in {scope}:", file=sys.stderr)
        for label, line_no, why in hits[:60]:
            print(f"  {label}:{line_no}: {why}", file=sys.stderr)
        if len(hits) > 60:
            print(f"  ... and {len(hits) - 60} more", file=sys.stderr)
        print("\nMove personal details to docs/local/ (git-ignored), *.private.md or the untracked .env, then retry.", file=sys.stderr)
        return 1
    print(f"check_private_data: OK - no private terms or secrets in {scope}.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
