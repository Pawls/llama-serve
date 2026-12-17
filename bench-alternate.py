"""Conversation cache bench: long conversations that take turns on one slot, as an agent and its subagent do.

usage: bench-alternate.py <base url> <model id> [--tokens 115000,70000] [--turns 4] [--max-tokens N] [--think]
                          [--arm NAME] [--jsonl FILE]

Each conversation opens with its own system prompt and seeded document of the given size. Every turn sends each
conversation once, in order, with its last reply and a ~1.5k-token user message added. A server that keeps both
histories reports nearly all of a returning prompt as cached; one that keeps a single history re-reads it all.
Thinking is off and replies are forced to full length (400 tokens, ignore_eos) unless --think, which drops the reasoning
from the history as most clients do and allows 8192 tokens, since a reply cut off while thinking adds nothing to the
history; the summary counts those.

Per request: prompt tokens, cached tokens, seconds before the first token (wait, restore and prompt read together),
decode tok/s, and the lowest free RAM and commit headroom while it ran.
Rows go to logs\\bench-alternate-<stamp>.jsonl (or --jsonl, appended), and a summary per conversation to the screen.
Needs Windows, run on the server's own PC (the memory figures are this machine's), with the server loaded and nothing
else using it. Standard library only.
"""
import argparse, ctypes, importlib, json, statistics, sys, threading, time, urllib.error
from pathlib import Path

concurrent = importlib.import_module("bench-concurrent")

TURN_TOKENS = 1500
TASK = "Summarize what the text above has in common with the earlier document, then describe three entries in detail."


class MemoryStatus(ctypes.Structure):
    _fields_ = [("dwLength", ctypes.c_ulong), ("dwMemoryLoad", ctypes.c_ulong),
                *((name, ctypes.c_ulonglong) for name in (
                    "ullTotalPhys", "ullAvailPhys", "ullTotalPageFile", "ullAvailPageFile",
                    "ullTotalVirtual", "ullAvailVirtual", "ullAvailExtendedVirtual"))]


def free_memory_gib() -> tuple[float, float]:
    """Free RAM and commit headroom, GiB."""
    status = MemoryStatus(dwLength=ctypes.sizeof(MemoryStatus))
    ctypes.windll.kernel32.GlobalMemoryStatusEx(ctypes.byref(status))
    return status.ullAvailPhys / 2**30, status.ullAvailPageFile / 2**30


class LowestMemory:
    """Samples free memory on a thread while the with-block runs and keeps the lowest values."""

    def __enter__(self):
        self.ram, self.commit = free_memory_gib()
        self._done = threading.Event()
        self._thread = threading.Thread(target=self._sample)
        self._thread.start()
        return self

    def _sample(self):
        while not self._done.wait(0.2):
            ram, commit = free_memory_gib()
            self.ram, self.commit = min(self.ram, ram), min(self.commit, commit)

    def __exit__(self, *_):
        self._done.set()
        self._thread.join()


def send(args, messages: list[dict]) -> tuple[dict, str]:
    """One request: its measurements and the reply's text."""
    payload = {"model": args.model, "max_tokens": args.max_tokens, "messages": messages}
    if not args.think:
        payload |= {"ignore_eos": True, "chat_template_kwargs": {"enable_thinking": False}}
    start = time.perf_counter()
    with LowestMemory() as lowest, concurrent.post(args.base_url, None, payload) as response:
        reply = json.load(response)
    wall = time.perf_counter() - start
    timings, choice = reply["timings"], reply["choices"][0]
    text = choice["message"].get("content") or ""
    row = {"prompt_tokens": timings["prompt_n"] + timings["cache_n"], "cached_tokens": timings["cache_n"],
           "before_first_token_s": round(wall - timings["predicted_ms"] / 1000, 2),
           "predicted_tokens": timings["predicted_n"], "decode_tps": round(timings["predicted_per_second"], 1),
           "finish_reason": choice.get("finish_reason"), "answered": bool(text),
           "wall_s": round(wall, 2), "min_free_ram_gib": round(lowest.ram, 1),
           "min_free_commit_gib": round(lowest.commit, 1)}
    return row, text


def summarize(rows: list[dict]) -> str:
    lines = [f"{'conversation':<13} {'first read s':>12} {'returns':>7} {'least cached':>12} {'most re-read':>12}"
             f" {'return wait s, median (max)':>27} {'decode tok/s':>12}"]
    for name in dict.fromkeys(r["conversation"] for r in rows):
        own = [r for r in rows if r["conversation"] == name]
        returns = own[1:]
        if not returns:
            lines.append(f"{name:<13} {own[0]['before_first_token_s']:>12} {0:>7}")
            continue
        waits = [r["before_first_token_s"] for r in returns]
        wait = f"{statistics.median(waits):.2f} ({max(waits):.2f})"
        lines.append(f"{name:<13} {own[0]['before_first_token_s']:>12} {len(returns):>7}"
                     f" {min(r['cached_tokens'] / r['prompt_tokens'] for r in returns):>12.1%}"
                     f" {max(r['prompt_tokens'] - r['cached_tokens'] for r in returns):>12}"
                     f" {wait:>27} {statistics.median(r['decode_tps'] for r in own):>12.1f}")
    lines.append(f"lowest free RAM {min(r['min_free_ram_gib'] for r in rows)} GiB, "
                 f"commit headroom {min(r['min_free_commit_gib'] for r in rows)} GiB, "
                 f"total {sum(r['wall_s'] for r in rows):.0f} s")
    unanswered = sum(not r["answered"] for r in rows)
    if unanswered:
        lines.append(f"WARNING: {unanswered} of {len(rows)} replies had no answer text; raise --max-tokens")
    return "\n".join(lines)


def main():
    ap = argparse.ArgumentParser(description=(__doc__ or "").splitlines()[0])
    ap.add_argument("base_url")
    ap.add_argument("model")
    ap.add_argument("--tokens", default="115000,70000", help="one opening prompt size per conversation")
    ap.add_argument("--turns", type=int, default=4, help="requests per conversation, the opening one included")
    ap.add_argument("--max-tokens", type=int, help="default 400, or 8192 with --think")
    ap.add_argument("--think", action="store_true")
    ap.add_argument("--arm", default="default")
    ap.add_argument("--jsonl", type=Path)
    args = ap.parse_args()
    if args.turns < 2:
        ap.error("--turns must be at least 2: the first request of a conversation has nothing to come back to")
    if sys.platform != "win32":
        ap.error("needs Windows: free memory is read through kernel32")
    args.max_tokens = args.max_tokens or (8192 if args.think else 400)
    args.base_url = args.base_url.rstrip("/")

    stamp = time.strftime("%Y%m%d-%H%M")
    jsonl = args.jsonl or Path(__file__).parent / "logs" / f"bench-alternate-{stamp}.jsonl"
    jsonl.parent.mkdir(parents=True, exist_ok=True)
    rows = []
    try:
        run(args, jsonl, rows)
    except urllib.error.HTTPError as e:
        sys.exit(f"HTTP {e.code} {e.read()[:500]!r}")
    finally:
        if rows:
            print(f"\n{args.arm}\n{summarize(rows)}\nrows in {jsonl}", flush=True)


def run(args, jsonl: Path, rows: list[dict]):
    """Takes the conversations through their turns, adding each request's row to rows and to the file as it finishes."""
    chars_per_token = concurrent.calibrate(args.base_url, args.model, None)
    run_seed = time.time_ns() // 1000  # fresh documents, so nothing is cached from an earlier run
    sizes = [int(size) for size in args.tokens.split(",")]
    histories = [[{"role": "system", "content": f"You are agent {i} of run {run_seed}."}] for i in range(len(sizes))]
    for turn in range(args.turns):
        for i, (size, history) in enumerate(zip(sizes, histories)):
            tokens = TURN_TOKENS if turn else size
            history.append(concurrent.document_message(tokens, chars_per_token, run_seed + 1000 * i + turn, TASK))
            row, text = send(args, history)
            history.append({"role": "assistant", "content": text})
            row = {"stamp": time.strftime("%Y-%m-%dT%H:%M:%S"), "arm": args.arm, "model": args.model,
                   "think": args.think, "conversation": f"{i}: {size}", "turn": turn, **row}
            rows.append(row)
            with jsonl.open("a", encoding="utf-8") as f:
                f.write(json.dumps(row) + "\n")
            print(json.dumps(row), flush=True)


if __name__ == "__main__":
    main()
