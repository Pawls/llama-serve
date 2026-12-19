"""Tests for ask-video.py: the script as a process against a fake server on a free loopback port. No engine, no GPU; the
clips are made with ffmpeg in a temp folder. Run by test-model-finder.ps1.
"""
import base64, json, subprocess, sys, tempfile, threading, unittest
from http.server import BaseHTTPRequestHandler, HTTPServer
from pathlib import Path

SCRIPT = Path(__file__).resolve().parents[2] / "ask-video.py"


def reply(finish_reason: str) -> dict:
    return {"choices": [{"message": {"content": "An answer."}, "finish_reason": finish_reason}],
            "usage": {"prompt_tokens": 1, "completion_tokens": 2}}


class AskVideoTests(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        folder = tempfile.TemporaryDirectory()
        cls.addClassCleanup(folder.cleanup)
        cls.folder = Path(folder.name)
        cls.video = cls.folder / "odd.mp4"
        # yuv444p, because libx264 cannot store an odd size in yuv420p: such files come from cropped window captures.
        subprocess.run(["ffmpeg", "-v", "error", "-f", "lavfi", "-i", "testsrc=size=641x481:rate=10:duration=3",
                        "-pix_fmt", "yuv444p", str(cls.video)], check=True)

    def ask(self, *options: str, payload: dict | None = reply("stop")):
        """Runs the script on a server that answers with payload, or hangs up when it is None. Returns the process and
        the request body."""
        requests = []

        class Handler(BaseHTTPRequestHandler):
            def do_POST(self):
                requests.append(json.loads(self.rfile.read(int(self.headers["Content-Length"]))))
                if payload is None:
                    return
                data = json.dumps(payload).encode()
                self.send_response(200)
                self.send_header("Content-Length", str(len(data)))
                self.end_headers()
                self.wfile.write(data)

            def log_message(self, *_):
                pass

        with HTTPServer(("127.0.0.1", 0), Handler) as server:
            threading.Thread(target=server.serve_forever, daemon=True).start()
            process = subprocess.run([sys.executable, str(SCRIPT), str(self.video), "What happens?", "--base-url",
                                      f"http://127.0.0.1:{server.server_port}", *options],
                                     capture_output=True, text=True, timeout=60)
            server.shutdown()
        return process, requests[0] if requests else None

    def sent_clip(self, body: dict) -> dict:
        url = body["messages"][0]["content"][0]["video_url"]["url"]
        clip = self.folder / "sent.mp4"
        clip.write_bytes(base64.b64decode(url.removeprefix("data:video/mp4;base64,")))
        probe = subprocess.run(["ffprobe", "-v", "error", "-select_streams", "v", "-show_entries",
                                "stream=width,height:format=duration", "-of", "json", str(clip)],
                               capture_output=True, text=True, check=True)
        found = json.loads(probe.stdout)
        return {**found["streams"][0], "duration": float(found["format"]["duration"])}

    def test_a_whole_file_goes_out_as_it_is_with_the_plain_question(self):
        process, body = self.ask()
        self.assertEqual((process.returncode, process.stdout.strip()), (0, "An answer."))
        self.assertEqual(body["messages"][0]["content"][1]["text"], "What happens?")
        self.assertEqual(self.sent_clip(body)["width"], 641)

    def test_a_slowed_part_of_an_odd_sized_recording(self):
        process, body = self.ask("--start", "0:01", "--length", "1", "--slow", "4")
        self.assertEqual(process.returncode, 0, process.stderr)
        clip = self.sent_clip(body)
        self.assertEqual((clip["width"], clip["height"]), (640, 480))
        self.assertAlmostEqual(clip["duration"], 4, delta=0.5)
        text = body["messages"][0]["content"][1]["text"]
        self.assertLess(text.index("divide its times by 4"), text.index("begins at 0:01"))
        self.assertTrue(text.endswith("What happens?"))

    def test_an_odd_width_is_rounded_down(self):
        process, body = self.ask("--width", "321")
        self.assertEqual(process.returncode, 0, process.stderr)
        self.assertEqual(self.sent_clip(body)["width"], 320)

    def test_a_server_that_hangs_up_is_named_without_a_traceback(self):
        process, _ = self.ask(payload=None)
        self.assertEqual(process.returncode, 1)
        self.assertIn("No reply from http://127.0.0.1:", process.stderr)
        self.assertNotIn("Traceback", process.stderr)

    def test_a_cut_off_answer_exits_1(self):
        process, _ = self.ask(payload=reply("length"))
        self.assertEqual(process.returncode, 1)
        self.assertIn("--max-tokens", process.stderr)


if __name__ == "__main__":
    unittest.main()
