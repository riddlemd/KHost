"""Tests for build/virustotal.py. Run: python3 -m unittest build/test_virustotal.py (no API key needed)."""
import hashlib
import json
import os
import sys
import tempfile
import threading
import unittest
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

sys.path.insert(0, os.path.dirname(os.path.abspath(__file__)))
import virustotal as vt  # noqa: E402

SHA_A = "a" * 64
SHA_B = "b" * 64


def report(label, sha, flagged=0, total=60):
    return vt.Report(label, sha, flagged, total)


class NotesLineTests(unittest.TestCase):
    def test_all_clean_reads_no_detections_once(self):
        line = vt.notes_line([report("Windows installer", SHA_A), report("Windows portable", SHA_B)])
        self.assertEqual(
            line,
            f"**VirusTotal scans** (no detections): [Windows installer](https://www.virustotal.com/gui/file/{SHA_A})"
            f" · [Windows portable](https://www.virustotal.com/gui/file/{SHA_B})")

    def test_a_flagged_file_says_how_many_engines_and_the_rest_say_clean(self):
        line = vt.notes_line([report("Windows installer", SHA_A, flagged=2, total=61), report("Windows portable", SHA_B)])
        self.assertTrue(line.startswith("**VirusTotal scans**: "))
        self.assertIn(f"[Windows installer](https://www.virustotal.com/gui/file/{SHA_A}) (2 of 61 engines flag it)", line)
        self.assertIn(f"[Windows portable](https://www.virustotal.com/gui/file/{SHA_B}) (no detections)", line)

    def test_files_keep_the_download_table_order(self):
        line = vt.notes_line([report("Mac portable", SHA_B), report("Windows installer", SHA_A)])
        self.assertLess(line.index("Windows installer"), line.index("Mac portable"))


class CountTests(unittest.TestCase):
    def test_suspicious_counts_as_flagged_and_engines_that_skipped_the_file_do_not_count(self):
        stats = {"malicious": 1, "suspicious": 2, "undetected": 55, "harmless": 2,
                 "type-unsupported": 9, "timeout": 1, "failure": 1}
        self.assertEqual(vt.Client._counts(stats), (3, 60))


class MergeNotesTests(unittest.TestCase):
    def test_goes_above_the_full_changelog_line(self):
        notes = "## Download\n\ntable\n\n**Full Changelog**: https://x/compare/v1...v2"
        merged = vt.merge_notes(notes, [report("Windows installer", SHA_A)])
        self.assertLess(merged.index("**VirusTotal scans**"), merged.index("**Full Changelog**"))
        self.assertIn("table\n\n**VirusTotal scans**", merged)

    def test_is_appended_when_there_is_no_changelog_line(self):
        merged = vt.merge_notes("Just notes", [report("Windows installer", SHA_A)])
        self.assertTrue(merged.startswith("Just notes\n\n**VirusTotal scans**"))

    def test_a_later_run_adds_its_files_and_keeps_the_earlier_ones(self):
        first = vt.merge_notes("**Full Changelog**: x", [report("Windows installer", SHA_A)])
        second = vt.merge_notes(first, [report("Mac installer", SHA_B)])
        self.assertEqual(second.count("**VirusTotal scans**"), 1)
        self.assertIn(f"[Windows installer](https://www.virustotal.com/gui/file/{SHA_A})", second)
        self.assertIn(f"[Mac installer](https://www.virustotal.com/gui/file/{SHA_B})", second)

    def test_a_rescan_replaces_that_files_link(self):
        first = vt.merge_notes("**Full Changelog**: x", [report("Windows installer", SHA_A)])
        second = vt.merge_notes(first, [report("Windows installer", SHA_B)])
        self.assertNotIn(SHA_A, second)
        self.assertIn(SHA_B, second)

    def test_an_earlier_flagged_file_stays_flagged_when_another_is_added(self):
        first = vt.merge_notes("**Full Changelog**: x", [report("Windows installer", SHA_A, flagged=1, total=60)])
        second = vt.merge_notes(first, [report("Mac installer", SHA_B)])
        self.assertIn("(1 of 60 engines flag it)", second)
        self.assertNotIn("(no detections):", second)

    def test_keeps_the_notes_line_endings(self):
        notes = "## Download\r\n\r\ntable\r\n\r\n**Full Changelog**: x"
        merged = vt.merge_notes(notes, [report("Windows installer", SHA_A)])
        self.assertNotIn("\n\n", merged.replace("\r\n", "\r"))  # no bare \n crept in
        self.assertIn("table\r\n\r\n**VirusTotal scans**", merged)

    def test_reads_back_the_line_written_by_hand_for_2_5_0(self):
        hand = ("**VirusTotal scans** (no detections): [Windows installer](https://www.virustotal.com/gui/file/"
                f"{SHA_A}) · [Mac portable](https://www.virustotal.com/gui/file/{SHA_B})")
        parsed = vt.parse_line(hand)
        self.assertEqual([(r.label, r.sha256, r.flagged) for r in parsed],
                         [("Windows installer", SHA_A, 0), ("Mac portable", SHA_B, 0)])


class FakeVirusTotal:
    """Just enough of the v3 API: known files, an upload URL, an upload, and analyses that finish on the 2nd poll."""

    def __init__(self, known=None, throttle_first=False):
        self.known = dict(known or {})  # sha -> (malicious, total)
        self.uploads = []
        self.polls = {}
        self.throttle_first = throttle_first
        self.requests = []
        self.keys = set()
        fake = self

        class Handler(BaseHTTPRequestHandler):
            def log_message(self, format, *args):  # noqa: A002 (quiet test output)
                pass

            def _json(self, code, body):
                data = json.dumps(body).encode()
                self.send_response(code)
                self.send_header("Content-Type", "application/json")
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def do_GET(self):
                fake.requests.append(("GET", self.path))
                fake.keys.add(self.headers.get("x-apikey"))
                if fake.throttle_first:
                    fake.throttle_first = False
                    return self._json(429, {"error": {"code": "QuotaExceededError"}})
                if self.path.startswith("/files/upload_url"):
                    return self._json(200, {"data": f"http://127.0.0.1:{fake.port}/upload"})
                if self.path.startswith("/files/"):
                    sha = self.path.split("/")[2]
                    if sha not in fake.known:
                        return self._json(404, {"error": {"code": "NotFoundError"}})
                    bad, total = fake.known[sha]
                    stats = {"malicious": bad, "suspicious": 0, "undetected": total - bad, "harmless": 0,
                             "type-unsupported": 5, "timeout": 0}
                    return self._json(200, {"data": {"attributes": {"last_analysis_stats": stats}}})
                if self.path.startswith("/analyses/"):
                    aid = self.path.split("/")[2]
                    fake.polls[aid] = fake.polls.get(aid, 0) + 1
                    status = "completed" if fake.polls[aid] >= 2 else "queued"
                    stats = {"malicious": 0, "suspicious": 0, "undetected": 58, "harmless": 0}
                    return self._json(200, {"data": {"attributes": {"status": status, "stats": stats}}})
                self._json(404, {})

            def do_POST(self):
                fake.requests.append(("POST", self.path))
                length = int(self.headers.get("Content-Length", 0))
                body = self.rfile.read(length)
                fake.uploads.append(body)
                self._json(200, {"data": {"type": "analysis", "id": f"an{len(fake.uploads)}"}})

        self.server = ThreadingHTTPServer(("127.0.0.1", 0), Handler)
        self.port = self.server.server_address[1]
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    @property
    def url(self):
        return f"http://127.0.0.1:{self.port}"

    def close(self):
        self.server.shutdown()


class ScanTests(unittest.TestCase):
    def setUp(self):
        self.dir = tempfile.TemporaryDirectory()
        self.addCleanup(self.dir.cleanup)

    def file(self, name, content):
        path = os.path.join(self.dir.name, name)
        with open(path, "wb") as f:
            f.write(content)
        return path, hashlib.sha256(content).hexdigest()

    def client(self, fake):
        self.addCleanup(fake.close)
        return vt.Client("secret-key", base_url=fake.url, gap_seconds=0, poll_seconds=0, timeout_seconds=30)

    def test_a_file_virustotal_already_knows_is_not_uploaded(self):
        path, sha = self.file("Setup.exe", b"known bytes")
        fake = FakeVirusTotal(known={sha: (0, 61)})
        result = self.client(fake).scan("Windows installer", path)
        self.assertEqual((result.sha256, result.flagged, result.total), (sha, 0, 61))
        self.assertEqual(fake.uploads, [])

    def test_a_new_file_is_uploaded_and_waited_for(self):
        path, sha = self.file("Portable.zip", b"new bytes")
        fake = FakeVirusTotal()
        result = self.client(fake).scan("Windows portable", path)
        self.assertEqual(len(fake.uploads), 1)
        self.assertIn(b"new bytes", fake.uploads[0])
        self.assertEqual((result.sha256, result.flagged, result.total), (sha, 0, 58))
        self.assertIn(("GET", "/analyses/an1"), fake.requests)

    def test_detections_are_counted_from_malicious_and_suspicious(self):
        path, sha = self.file("Setup.exe", b"flagged")
        fake = FakeVirusTotal(known={sha: (3, 60)})
        result = self.client(fake).scan("Windows installer", path)
        self.assertEqual((result.flagged, result.total), (3, 60))

    def test_a_rate_limit_answer_is_waited_out_and_retried(self):
        path, sha = self.file("Setup.exe", b"busy")
        fake = FakeVirusTotal(known={sha: (0, 60)}, throttle_first=True)
        client = self.client(fake)
        client.throttle_wait_seconds = 0
        self.assertEqual(client.scan("Windows installer", path).total, 60)

    def test_the_key_goes_in_the_header(self):
        path, sha = self.file("Setup.exe", b"k")
        fake = FakeVirusTotal(known={sha: (0, 60)})
        self.client(fake).scan("Windows installer", path)
        self.assertEqual(fake.keys, {"secret-key"})

    def test_a_scan_that_never_finishes_gives_up(self):
        path, _ = self.file("Setup.exe", b"slow")
        fake = FakeVirusTotal()
        self.addCleanup(fake.close)
        client = vt.Client("k", base_url=fake.url, gap_seconds=0, poll_seconds=0, timeout_seconds=0)
        with self.assertRaises(vt.ScanError):
            client.scan("Windows installer", path)


class OutcomeTests(unittest.TestCase):
    """How the run ends: the notes always give the counts, so only a file many engines flag fails it."""

    def test_nothing_flagged_passes_quietly(self):
        # Given two clean files
        reports = [report("Windows installer", SHA_A), report("Windows portable", SHA_B)]
        # When the outcome is worked out
        code, message = vt.outcome(reports)
        # Then the run passes with nothing to annotate
        self.assertEqual((code, message), (0, None))

    def test_up_to_the_allowed_engines_on_a_file_is_a_warning(self):
        # Given one file flagged by exactly as many engines as are allowed
        reports = [report("Windows installer", SHA_A), report("Windows portable", SHA_B, flagged=vt.MAX_DETECTIONS, total=56)]
        # When the outcome is worked out
        code, message = vt.outcome(reports)
        # Then the run passes, with a warning naming the file and its count
        self.assertEqual(code, 0)
        self.assertTrue(message.startswith("::warning::"))
        self.assertIn(f"Windows portable ({vt.MAX_DETECTIONS}/56)", message)

    def test_one_engine_over_the_allowed_on_any_file_fails(self):
        # Given one file within the allowance and another one engine over it
        reports = [report("Windows installer", SHA_A, flagged=1), report("Windows portable", SHA_B, flagged=vt.MAX_DETECTIONS + 1, total=56)]
        # When the outcome is worked out
        code, message = vt.outcome(reports)
        # Then the run fails, with an error naming both flagged files
        self.assertEqual(code, 1)
        self.assertTrue(message.startswith("::error::"))
        self.assertIn(f"Windows portable ({vt.MAX_DETECTIONS + 1}/56)", message)
        self.assertIn("Windows installer (1/60)", message)

    def test_five_engines_are_allowed_per_file(self):
        # Given the shipped allowance
        # When it is read
        # Then it is five, the number agreed for unsigned builds
        self.assertEqual(vt.MAX_DETECTIONS, 5)


class MainTests(unittest.TestCase):
    def run_main(self, known_bad, notes="## Download\n\ntable\n\n**Full Changelog**: x"):
        """The whole command against the fake API, with a stand-in `gh` that serves and records the notes."""
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        setup = os.path.join(tmp.name, "KHost.App-win-Setup.exe")
        with open(setup, "wb") as f:
            f.write(b"setup bytes")
        sha = hashlib.sha256(b"setup bytes").hexdigest()
        fake = FakeVirusTotal(known={sha: (known_bad, 61)})
        self.addCleanup(fake.close)

        notes_in = os.path.join(tmp.name, "notes.md")
        with open(notes_in, "w", newline="") as f:
            f.write(notes)
        notes_out = os.path.join(tmp.name, "edited.md")
        gh = os.path.join(tmp.name, "gh")
        with open(gh, "w") as f:
            f.write(f"""#!/bin/sh
case "$2" in
  view) cat '{notes_in}'; echo ;;
  edit) while [ "$1" != --notes-file ]; do shift; done; cp "$2" '{notes_out}' ;;
esac
""")
        os.chmod(gh, 0o755)
        env = {**os.environ, "VT_API_KEY": "k", "VT_API_URL": fake.url, "VT_GAP_SECONDS": "0",
               "VT_POLL_SECONDS": "0", "PATH": tmp.name + os.pathsep + os.environ["PATH"]}
        code = vt.main(["--tag", "v9.9.9", "--repo", "o/r", "--file", f"Windows installer={setup}"], env=env)
        with open(notes_out, newline="") as f:
            return code, f.read(), sha

    @unittest.skipIf(os.name == "nt", "the stand-in gh is a shell script")
    def test_a_clean_file_ends_up_on_the_release_page_and_exits_0(self):
        code, notes, sha = self.run_main(known_bad=0)
        self.assertEqual(code, 0)
        self.assertIn(f"table\n\n**VirusTotal scans** (no detections): [Windows installer]({vt.GUI}{sha})\n\n**Full Changelog**", notes)

    @unittest.skipIf(os.name == "nt", "the stand-in gh is a shell script")
    def test_notes_edited_by_hand_on_github_keep_their_line_endings(self):
        # Notes edited in GitHub's page use \r\n; reading gh's output as text would turn them into \n.
        _, notes, _ = self.run_main(known_bad=0, notes="## Download\r\n\r\ntable\r\n\r\n**Full Changelog**: x")
        self.assertIn("table\r\n\r\n**VirusTotal scans**", notes)
        self.assertNotIn("\n\n", notes.replace("\r\n", "\r"))

    @unittest.skipIf(os.name == "nt", "the stand-in gh is a shell script")
    def test_a_file_flagged_by_more_engines_than_allowed_is_written_up_and_exits_1(self):
        # Given a file six engines flag
        # When the scan runs
        code, notes, _ = self.run_main(known_bad=6)
        # Then the notes give the count and the run fails
        self.assertEqual(code, 1)
        self.assertIn("(6 of 61 engines flag it)", notes)

    @unittest.skipIf(os.name == "nt", "the stand-in gh is a shell script")
    def test_a_file_flagged_by_a_few_engines_is_still_written_up_but_exits_0(self):
        # Given a file two engines flag
        # When the scan runs
        code, notes, _ = self.run_main(known_bad=2)
        # Then the notes still give the count, and the run passes
        self.assertEqual(code, 0)
        self.assertIn("(2 of 61 engines flag it)", notes)

    def run_main_without_the_release_page(self, known_bad):
        """The whole command against the fake API, with only the notes update stood in, so it runs on every OS."""
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        setup = os.path.join(tmp.name, "KHost.App-win-Setup.exe")
        with open(setup, "wb") as f:
            f.write(b"setup bytes")
        fake = FakeVirusTotal(known={hashlib.sha256(b"setup bytes").hexdigest(): (known_bad, 61)})
        self.addCleanup(fake.close)
        env = {"VT_API_KEY": "k", "VT_API_URL": fake.url, "VT_GAP_SECONDS": "0", "VT_POLL_SECONDS": "0"}
        written = []
        real = vt.update_release
        vt.update_release = lambda repo, tag, reports, env: written.extend(reports)
        try:
            code = vt.main(["--tag", "v9.9.9", "--repo", "o/r", "--file", f"Windows installer={setup}"], env=env)
        finally:
            vt.update_release = real
        return code, written

    def test_the_exit_code_follows_the_allowance(self):
        # Given one file within the allowance and one over it
        # When each is scanned
        within, written = self.run_main_without_the_release_page(known_bad=vt.MAX_DETECTIONS)
        over, _ = self.run_main_without_the_release_page(known_bad=vt.MAX_DETECTIONS + 1)
        # Then only the one over it fails the run, and the release page gets the count either way
        self.assertEqual((within, over), (0, 1))
        self.assertEqual([r.flagged for r in written], [vt.MAX_DETECTIONS])

    def test_no_key_skips_without_failing(self):
        env = {k: v for k, v in os.environ.items() if k != "VT_API_KEY"}
        code = vt.main(["--tag", "v1.0.0", "--repo", "o/r", "--file", "Windows installer=/nope"], env=env)
        self.assertEqual(code, 0)

    def test_a_bad_file_argument_is_refused(self):
        code = vt.main(["--tag", "v1.0.0", "--repo", "o/r", "--file", "no-equals-sign"], env={"VT_API_KEY": "k"})
        self.assertEqual(code, 2)


if __name__ == "__main__":
    unittest.main()
