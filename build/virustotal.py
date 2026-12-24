"""Scans release files on VirusTotal and puts the report links on the GitHub release page.

Usage:
  python build/virustotal.py --tag v2.6.0 --repo riddlemd/KHost \
      --file "Windows installer=artifacts/velopack/KHost.App-win-Setup.exe" \
      --file "Windows portable=artifacts/velopack/KHost.App-win-Portable.zip"

Each file is looked up by its SHA-256 first; only a file VirusTotal has never seen is uploaded, and the
script waits for that scan to finish. The release notes then get one line under the download table:
  **VirusTotal scans** (no detections): [Windows installer](…) · [Windows portable](…)
A later run for other files of the same release (the Mac files, uploaded from a Mac) adds its links to
the same line and keeps the ones already there.

Environment:
  VT_API_KEY   the VirusTotal API key. Without it the script prints a notice and exits 0, so a release
               never fails because the key isn't set up yet.
  GH_TOKEN     for `gh release edit` (in GitHub Actions; on a Mac, `gh auth` is enough).

Exit codes: 0 scanned clean, or no file flagged by more than MAX_DETECTIONS (5) engines (a warning names
any that were), or skipped: no key; 1 a file was flagged by more than 5 engines (the notes still say so,
with the count); 2 the scan or the notes update failed.

Free API limits (4 requests a minute, 500 a day, files up to 650 MB) fit a release of four files:
requests are spaced 16 seconds apart, and a 429 answer is waited out and retried.
"""
import argparse
import hashlib
import json
import os
import re
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
import uuid

API = "https://www.virustotal.com/api/v3"
GUI = "https://www.virustotal.com/gui/file/"
HEADING = "**VirusTotal scans**"
# The download table's order; any other label goes after these.
ORDER = ["Windows installer", "Windows portable", "Mac installer", "Mac portable"]
# Uploads up to 32 MB may go straight to /files; bigger ones need a one-time upload URL.
DIRECT_UPLOAD_LIMIT = 32 * 1024 * 1024
# The scan is for the people downloading, who read the counts in the notes. An unsigned build draws the odd
# false positive from a lone engine, so only more than this many on one file ends the run red.
MAX_DETECTIONS = 5


class ScanError(Exception):
    pass


class Report:
    """One file's result: how many engines flagged it, out of how many that gave a verdict."""

    def __init__(self, label, sha256, flagged, total):
        self.label, self.sha256, self.flagged, self.total = label, sha256, flagged, total

    @property
    def url(self):
        return GUI + self.sha256


# ---- the notes line ----------------------------------------------------------------------------------

def _ordered(reports):
    def key(r):
        return (ORDER.index(r.label), "") if r.label in ORDER else (len(ORDER), r.label)
    return sorted(reports, key=key)


def notes_line(reports):
    reports = _ordered(reports)
    if all(r.flagged == 0 for r in reports):
        return f"{HEADING} (no detections): " + " · ".join(f"[{r.label}]({r.url})" for r in reports)

    def part(r):
        verdict = f"{r.flagged} of {r.total} engines flag it" if r.flagged else "no detections"
        return f"[{r.label}]({r.url}) ({verdict})"
    return f"{HEADING}: " + " · ".join(part(r) for r in reports)


_LINK = re.compile(r"\[([^\]]+)\]\(" + re.escape(GUI) + r"([0-9a-f]{64})\)(?: \((?:(\d+) of (\d+) engines flag it|no detections)\))?")


def parse_line(line):
    """Reads a line notes_line wrote (or the one written by hand for 2.5.0) back into reports."""
    return [Report(m.group(1), m.group(2), int(m.group(3) or 0), int(m.group(4) or 0)) for m in _LINK.finditer(line)]


def merge_notes(notes, reports):
    """The notes with the VirusTotal line holding these reports plus any already there for other files."""
    newline = "\r\n" if "\r\n" in notes else "\n"
    lines = notes.split(newline)
    at = next((i for i, l in enumerate(lines) if l.startswith(HEADING)), None)

    merged = {r.label: r for r in (parse_line(lines[at]) if at is not None else [])}
    merged.update({r.label: r for r in reports})
    line = notes_line(list(merged.values()))

    if at is not None:
        lines[at] = line
        return newline.join(lines)

    changelog = next((i for i, l in enumerate(lines) if l.startswith("**Full Changelog**")), None)
    if changelog is None:
        return notes.rstrip(newline) + newline + newline + line
    # Its own paragraph, straight above the changelog line.
    return newline.join(lines[:changelog] + [line, ""] + lines[changelog:])


# ---- VirusTotal ----------------------------------------------------------------------------------

class Client:
    def __init__(self, api_key, base_url=API, gap_seconds=16, poll_seconds=30, timeout_seconds=1800):
        self.api_key = api_key
        self.base_url = base_url.rstrip("/")
        self.gap_seconds = gap_seconds          # the free API allows 4 requests a minute
        self.poll_seconds = poll_seconds
        self.timeout_seconds = timeout_seconds  # a big upload can queue for several minutes
        self.throttle_wait_seconds = 60
        self._last = 0.0

    def _request(self, method, url, body=None, headers=None):
        for attempt in range(5):
            wait = self._last + self.gap_seconds - time.monotonic()
            if wait > 0:
                time.sleep(wait)
            self._last = time.monotonic()
            req = urllib.request.Request(url, data=body, method=method,
                                         headers={"x-apikey": self.api_key, "accept": "application/json", **(headers or {})})
            try:
                with urllib.request.urlopen(req, timeout=600) as resp:
                    return resp.status, json.loads(resp.read() or b"{}")
            except urllib.error.HTTPError as e:
                if e.code == 429 and attempt < 4:
                    time.sleep(self.throttle_wait_seconds)
                    continue
                try:
                    detail = json.loads(e.read() or b"{}")
                except ValueError:
                    detail = {}
                return e.code, detail
            except (urllib.error.URLError, TimeoutError) as e:
                if attempt < 4:
                    time.sleep(self.throttle_wait_seconds)
                    continue
                raise ScanError(f"{method} {url.split('?')[0]}: {e}") from e
        raise ScanError(f"{method} {url}: still rate-limited after 5 tries")

    @staticmethod
    def _counts(stats):
        flagged = stats.get("malicious", 0) + stats.get("suspicious", 0)
        # Engines that gave a verdict; "type-unsupported", "timeout" and "failure" didn't look at it.
        total = flagged + stats.get("undetected", 0) + stats.get("harmless", 0)
        return flagged, total

    def _upload(self, path):
        size = os.path.getsize(path)
        url = self.base_url + "/files"
        if size > DIRECT_UPLOAD_LIMIT:
            status, body = self._request("GET", self.base_url + "/files/upload_url")
            if status != 200 or not isinstance(body.get("data"), str):
                raise ScanError(f"no upload URL (HTTP {status}): {body.get('error', body)}")
            url = body["data"]

        boundary = uuid.uuid4().hex
        name = os.path.basename(path)
        with open(path, "rb") as f:
            content = f.read()
        payload = (f"--{boundary}\r\nContent-Disposition: form-data; name=\"file\"; filename=\"{name}\"\r\n"
                   f"Content-Type: application/octet-stream\r\n\r\n").encode() + content + f"\r\n--{boundary}--\r\n".encode()
        status, body = self._request("POST", url, payload, {"Content-Type": f"multipart/form-data; boundary={boundary}"})
        analysis = body.get("data", {}).get("id") if isinstance(body.get("data"), dict) else None
        if status != 200 or not analysis:
            raise ScanError(f"upload of {name} failed (HTTP {status}): {body.get('error', body)}")
        return analysis

    def scan(self, label, path):
        sha = hashlib.sha256()
        with open(path, "rb") as f:
            for chunk in iter(lambda: f.read(1 << 20), b""):
                sha.update(chunk)
        sha256 = sha.hexdigest()

        status, body = self._request("GET", f"{self.base_url}/files/{sha256}")
        stats = body.get("data", {}).get("attributes", {}).get("last_analysis_stats") if status == 200 else None
        if stats:
            print(f"{label}: VirusTotal already has {os.path.basename(path)}")
            return Report(label, sha256, *self._counts(stats))
        if status not in (200, 404):
            raise ScanError(f"looking up {label} failed (HTTP {status}): {body.get('error', body)}")

        print(f"{label}: uploading {os.path.basename(path)} ({os.path.getsize(path) // (1024 * 1024)} MB)")
        analysis = self._upload(path)
        deadline = time.monotonic() + self.timeout_seconds
        while True:
            status, body = self._request("GET", f"{self.base_url}/analyses/{analysis}")
            attrs = body.get("data", {}).get("attributes", {}) if status == 200 else {}
            if attrs.get("status") == "completed":
                return Report(label, sha256, *self._counts(attrs.get("stats", {})))
            if time.monotonic() >= deadline:
                raise ScanError(f"{label}: the scan did not finish in {self.timeout_seconds // 60} minutes")
            time.sleep(self.poll_seconds)


# ---- the release page ----------------------------------------------------------------------------------

def _gh(env, *args):
    # Bytes, decoded by hand: text mode would turn the \r\n of notes edited on GitHub's page into \n.
    result = subprocess.run(["gh", *args], capture_output=True, env=dict(env))
    if result.returncode != 0:
        raise ScanError(f"gh {args[0]} {args[1]} failed: {result.stderr.decode('utf-8', 'replace').strip()}")
    return result.stdout.decode("utf-8")


def update_release(repo, tag, reports, env):
    notes = _gh(env, "release", "view", tag, "--repo", repo, "--json", "body", "--jq", ".body")
    # --jq ends the body with one \n of its own (\n on every platform), on top of any the notes have.
    notes = notes[:-1] if notes.endswith("\n") else notes
    merged = merge_notes(notes, reports)
    with tempfile.NamedTemporaryFile("w", suffix=".md", delete=False, encoding="utf-8", newline="") as f:
        f.write(merged)
    try:
        _gh(env, "release", "edit", tag, "--repo", repo, "--notes-file", f.name)
    finally:
        os.unlink(f.name)


def main(argv=None, env=None):
    env = os.environ if env is None else env
    parser = argparse.ArgumentParser(description=__doc__.split("\n\n")[0])
    parser.add_argument("--tag", required=True, help="the release's tag, e.g. v2.6.0")
    parser.add_argument("--repo", required=True, help="owner/name")
    parser.add_argument("--file", action="append", required=True, metavar="LABEL=PATH",
                        help='e.g. "Windows installer=artifacts/velopack/KHost.App-win-Setup.exe"; repeatable')
    args = parser.parse_args(argv)

    files = []
    for item in args.file:
        label, sep, path = item.partition("=")
        if not sep or not label.strip() or not path.strip():
            print(f"::error::--file needs LABEL=PATH, got '{item}'")
            return 2
        files.append((label.strip(), path.strip()))

    key = env.get("VT_API_KEY", "").strip()
    if not key:
        print("::notice::VT_API_KEY is not set; skipping the VirusTotal scan")
        return 0

    # The URL and timings are only ever changed by the tests.
    client = Client(key, base_url=env.get("VT_API_URL", API),
                    gap_seconds=float(env.get("VT_GAP_SECONDS", 16)), poll_seconds=float(env.get("VT_POLL_SECONDS", 30)))
    try:
        reports = [client.scan(label, path) for label, path in files]
        update_release(args.repo, args.tag, reports, env)
    except (ScanError, OSError) as e:
        print(f"::error::VirusTotal: {e}")
        return 2

    for r in reports:
        verdict = f"{r.flagged} of {r.total} engines flag it" if r.flagged else f"no detections ({r.total} engines)"
        print(f"{r.label}: {verdict} - {r.url}")
    code, message = outcome(reports)
    if message:
        print(message)
    return code


def outcome(reports, allowed=MAX_DETECTIONS):
    """The exit code and the annotation for these results: a few engines flagging a file is a warning, more fail."""
    flagged = [r for r in reports if r.flagged]
    if not flagged:
        return 0, None
    summary = ", ".join(f"{r.label} ({r.flagged}/{r.total})" for r in flagged)
    if all(r.flagged <= allowed for r in flagged):
        return 0, (f"::warning::VirusTotal: {summary}, within the {allowed} engines allowed per file. "
                   "The notes give the count and link the reports.")
    return 1, (f"::error::VirusTotal flagged {summary}, over the {allowed} engines allowed per file. "
               "The release is published and its notes say so; check the reports for a false positive.")


if __name__ == "__main__":
    sys.exit(main())
