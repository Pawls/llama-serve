"""Ask Muse Glimmer 1.5 about a video file.

  python ask-video.py recording.mp4 "What goes wrong, and at what time?"
  python ask-video.py recording.mp4 "Does the door clip the wall?" --start 1:20 --length 5 --slow 8
  python ask-video.py recording.mp4 "..." --base-url http://127.0.0.1:8412 --model <ninfer model id>

The clip goes inside the request, so the server needs no access to the file. The answer is printed on stdout, the
token counts and time on stderr. The model sees about one frame per second, so use --slow for fast motion: 8 shows it
about eight frames per second of the original (README § Asking about a video).
Needs a running server, and ffmpeg on PATH for --start, --length, --slow and --width (they make a temporary copy).
"""
import argparse
import base64
import http.client
import json
import mimetypes
import subprocess
import sys
import tempfile
import time
import urllib.error
import urllib.request
from pathlib import Path


def parse_args():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("video", type=Path)
    parser.add_argument("question")
    parser.add_argument("--model", default="muse-glimmer-1.5-q4")
    parser.add_argument("--base-url", default="http://127.0.0.1:8410")
    parser.add_argument("--start", help="where the clip begins: seconds or m:ss")
    parser.add_argument("--length", help="how much of it to send: seconds or m:ss")
    parser.add_argument("--slow", type=float, default=1, help="slow the copy down this many times")
    parser.add_argument("--width", type=int, help="width in pixels to scale the copy to")
    parser.add_argument("--max-tokens", type=int, default=32768, help="thinking and answer together")
    return parser.parse_args()


def make_clip(args, target):
    """Write the requested part of the video to target."""
    command = ["ffmpeg", "-v", "error", "-y"]
    if args.start:
        command += ["-ss", args.start]
    if args.length:
        command += ["-t", args.length]  # before -i: it counts seconds of the original, not of a slowed copy
    command += ["-i", str(args.video)]
    filters = []
    if args.slow != 1:
        filters.append(f"setpts={args.slow}*PTS")
    # libx264 refuses odd sizes, which cropped window captures have.
    filters.append(f"scale={args.width // 2 * 2}:-2" if args.width else "scale=trunc(iw/2)*2:trunc(ih/2)*2")
    subprocess.run([*command, "-vf", ",".join(filters), "-an", "-c:v", "libx264", "-crf", "18", "-pix_fmt", "yuv420p", str(target)], check=True)


def question_text(args):
    """The question, with how the copy's times map to the original's, so the answer uses the original's."""
    notes = []
    if args.slow != 1:
        notes.append(f"This clip is slowed down {args.slow:g} times: divide its times by {args.slow:g}.")
    if args.start:
        notes.append(f"It begins at {args.start} of the original recording: add that to its times.")
    if notes:
        notes.append("Give times in the original recording.")
    return " ".join([*notes, args.question])


def ask(args, video):
    mime = mimetypes.guess_type(video.name)[0] or "video/mp4"
    data = base64.b64encode(video.read_bytes()).decode()
    body = {
        "model": args.model,
        "max_tokens": args.max_tokens,
        "messages": [{"role": "user", "content": [
            {"type": "video_url", "video_url": {"url": f"data:{mime};base64,{data}"}},
            {"type": "text", "text": question_text(args)},
        ]}],
    }
    request = urllib.request.Request(f"{args.base_url}/v1/chat/completions", json.dumps(body).encode(),
                                     {"Content-Type": "application/json"})
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))  # the system proxy hangs long requests
    with opener.open(request, timeout=3600) as response:
        return json.load(response)


def main():
    args = parse_args()
    if not args.video.is_file():
        sys.exit(f"{args.video} not found.")
    started = time.time()
    try:
        if args.start or args.length or args.slow != 1 or args.width:
            with tempfile.TemporaryDirectory() as folder:
                clip = Path(folder) / "clip.mp4"
                make_clip(args, clip)
                reply = ask(args, clip)
        else:
            reply = ask(args, args.video)
    except FileNotFoundError:
        sys.exit("ffmpeg is not on PATH.")
    except subprocess.CalledProcessError:
        sys.exit("ffmpeg could not make the clip (its message is above).")
    except urllib.error.HTTPError as error:
        sys.exit(f"HTTP {error.code}: {error.read().decode(errors='replace')[:500]}")
    except (urllib.error.URLError, http.client.HTTPException, ConnectionError, TimeoutError) as error:
        sys.exit(f"No reply from {args.base_url}: {error}")

    choice = reply["choices"][0]
    print(choice["message"].get("content") or "")
    usage = reply["usage"]
    print(f"[{usage['prompt_tokens']} tokens read, {usage['completion_tokens']} written, "
          f"{time.time() - started:.0f} s]", file=sys.stderr)
    if choice["finish_reason"] == "length":
        sys.exit(f"Cut off at {args.max_tokens} tokens; raise --max-tokens.")


if __name__ == "__main__":
    main()
