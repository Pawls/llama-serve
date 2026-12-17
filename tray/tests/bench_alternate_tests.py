"""Tests for bench-alternate.py: the script as a process against a fake server on a free loopback port. No engine, no
GPU; its rows go to a temp folder. Run by test-model-finder.ps1.
"""
import json, subprocess, sys, tempfile, threading, unittest
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / "bench-alternate.py"
TIMINGS = {"prompt_n": 100, "cache_n": 900, "predicted_n": 50, "predicted_ms": 1.0, "predicted_per_second": 100.0}


def reply(content: str, finish_reason: str) -> tuple[int, dict]:
    return 200, {"choices": [{"message": {"content": content}, "finish_reason": finish_reason}], "timings": TIMINGS}


ANSWERED = reply("An answer.", "stop")
CUT_OFF_WHILE_THINKING = reply("", "length")
REFUSED = 400, {"error": {"message": "prompt is over the context"}}


def run_bench(replies: list, *options: str) -> tuple[subprocess.CompletedProcess, list[dict], list[dict]]:
    """Runs the bench on a server that gives these replies in order, after one for the calibration request. Returns the
    process, the request bodies after calibration and the rows written."""
    pending, requests = [ANSWERED, *replies], []

    class Handler(BaseHTTPRequestHandler):
        def do_POST(self):
            requests.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
            status, payload = pending.pop(0)
            data = json.dumps(payload).encode()
            self.send_response(status)
            self.send_header("Content-Length", str(len(data)))
            self.end_headers()
            self.wfile.write(data)

        def log_message(self, *_):
            pass

    with HTTPServer(("127.0.0.1", 0), Handler) as server, tempfile.TemporaryDirectory() as folder:
        threading.Thread(target=server.serve_forever, daemon=True).start()
        rows = Path(folder) / "rows.jsonl"
        command = [sys.executable, str(SCRIPT), f"http://127.0.0.1:{server.server_port}", "model-a",
                   "--tokens", "200,100", "--turns", "2", "--jsonl", str(rows), *options]
        process = subprocess.run(command, capture_output=True, text=True, timeout=60)
        server.shutdown()
        written = [json.loads(line) for line in rows.read_text(encoding="utf-8").splitlines()]
    return process, requests[1:], written


class BenchAlternate(unittest.TestCase):
    def test_a_full_run_exits_0_and_reports_the_cached_share(self):
        process, requests, rows = run_bench([ANSWERED] * 4)
        self.assertEqual(process.returncode, 0, process.stderr)
        self.assertEqual([r["max_tokens"] for r in requests], [400] * 4)
        self.assertEqual(len(rows), 4)
        self.assertIn("90.0%", process.stdout)
        self.assertNotIn("no answer text", process.stdout)

    def test_thinking_gets_room_to_finish(self):
        _, requests, _ = run_bench([ANSWERED] * 4, "--think")
        self.assertEqual([r["max_tokens"] for r in requests], [8192] * 4)

    def test_a_given_limit_wins_over_the_thinking_default(self):
        _, requests, _ = run_bench([ANSWERED] * 4, "--think", "--max-tokens", "3000")
        self.assertEqual([r["max_tokens"] for r in requests], [3000] * 4)

    def test_replies_cut_off_while_thinking_are_reported(self):
        process, _, rows = run_bench([ANSWERED, CUT_OFF_WHILE_THINKING, ANSWERED, CUT_OFF_WHILE_THINKING], "--think")
        self.assertEqual([r.get("finish_reason") for r in rows], ["stop", "length", "stop", "length"])
        self.assertIn("2 of 4 replies had no answer text", process.stdout)

    def test_an_http_error_shows_the_servers_words_and_the_finished_turns(self):
        process, _, rows = run_bench([ANSWERED, ANSWERED, ANSWERED, REFUSED])
        self.assertEqual(process.returncode, 1)
        self.assertEqual(len(rows), 3)
        self.assertIn("HTTP 400", process.stderr)
        self.assertIn("prompt is over the context", process.stderr)
        self.assertNotIn("Traceback", process.stderr)
        self.assertIn("lowest free RAM", process.stdout)


if __name__ == "__main__":
    unittest.main()
