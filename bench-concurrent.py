"""Concurrency bench: N streams at once against one OpenAI-style server, for a server with batch slots.

usage: bench-concurrent.py <base url> <model id> [--streams 1,2,3] [--rounds 3] [--arm NAME] [--reader]
                           [--jsonl FILE] [--token TOKEN]

Each stream sends its own ~2k-token seeded pseudo-prose prompt (a different seed per stream and round, so no
request reuses another's cached prompt) plus bench-depth.ps1's code task, thinking off, max_tokens 512 forced to
full length (ignore_eos). Time to first token is the first SSE chunk with content; decode tok/s is the tokens after
it over the time after it. Each round starts with a short warm-up request.

--reader adds a ~50k-token request 5 s after the writers start (the writers then ask for --reader-writer-tokens so
they outlast the read) and records each writer's slowest tok/s over 1 s windows while the reader reads its prompt.

Rows go to logs\\bench-concurrent-<stamp>.jsonl (or --jsonl, appended: run each arm into the same file, one round
per call, to interleave arms across restarts); the .txt beside it is the summary of the whole file, per arm and
stream count: the median across rounds of the per-stream median tok/s, of the total, and of time to first token.
Needs the server loaded and nothing else using the GPUs. Standard library only.
"""
import argparse, http.client, json, random, statistics, threading, time, urllib.error, urllib.request
from pathlib import Path

WORDS = ("river market signal copper lantern harvest orbit ledger meadow engine canyon velvet archive thunder pilgrim "
         "quartz harbor falcon garden mirror compass winter saddle beacon cobalt timber ember glacier orchard parcel "
         "violet anchor bridge candle desert feather glyph hollow island jasper kettle lumber marble needle oyster "
         "pepper quiver ribbon silver tunnel umber vessel walnut yarrow zephyr ancient bitter careful distant eager "
         "fragile gentle hidden idle jagged keen lucid mellow narrow open patient quiet rapid steady tender urgent vivid "
         "weary young carries follows gathers measures builds crosses divides echoes forgets guards holds invites joins "
         "keeps lifts moves notes opens passes questions reaches sends turns under beyond before across between within").split()
CODE_TASK = ("Ignore the document above. Write a complete, well-commented Python module implementing an in-place "
             "quicksort, a merge sort and a heap sort, with type hints, docstrings and pytest tests for each.")
READER_TASK = "Ignore the document above. Reply with OK."
CHARS_PER_TOKEN = 5.0  # first guess; calibrate() replaces it from the server's own count
OPENER = urllib.request.build_opener(urllib.request.ProxyHandler({}))  # the system proxy hangs long requests


def filler(chars: int, seed: int) -> str:
    """bench-depth.ps1's seeded pseudo-prose: numbered entries of 8-16 words, a blank line every sixth."""
    rng = random.Random(seed)
    parts, size, n = [], 0, 0
    while size < chars:
        n += 1
        s = " ".join(rng.choice(WORDS) for _ in range(rng.randint(8, 16)))
        entry = f"Entry {n}. {s[0].upper()}{s[1:]}. " + ("\n\n" if n % 6 == 0 else "")
        parts.append(entry)
        size += len(entry)
    return "".join(parts)


def document_message(tokens: int, chars_per_token: float, seed: int, task: str) -> dict:
    """A user message of about this many tokens: a seeded document, then the task."""
    text = filler(int(tokens * chars_per_token * 0.97), seed)
    return {"role": "user", "content": f"<document>\n{text}\n</document>\n\n{task}"}


def body(model: str, tokens: int, seed: int, task: str, max_tokens: int, stream: bool) -> dict:
    b = {"model": model, "max_tokens": max_tokens, "ignore_eos": True, "stream": stream,
         "chat_template_kwargs": {"enable_thinking": False},
         "messages": [document_message(tokens, CHARS_PER_TOKEN, seed, task)]}
    if stream:
        b["stream_options"] = {"include_usage": True}
    return b


def post(base: str, token: str | None, payload: dict):
    headers = {"Content-Type": "application/json"}
    if token:
        headers["Authorization"] = f"Bearer {token}"
    req = urllib.request.Request(base + "/v1/chat/completions", json.dumps(payload).encode(), headers)
    return OPENER.open(req, timeout=3600)


def calibrate(base: str, model: str, token: str | None) -> float:
    text_tokens = 8000
    with post(base, token, body(model, text_tokens, 1, "Reply with OK.", 1, False)) as r:
        reply = json.load(r)
    usage = reply.get("usage") or {}
    timings = reply.get("timings") or {}
    n = usage.get("prompt_tokens") or (timings.get("prompt_n", 0) + timings.get("cache_n", 0))
    return int(text_tokens * CHARS_PER_TOKEN * 0.97) / max(1, n)


def run_stream(base, token, payload, start_gate: threading.Event, result: dict):
    """One streamed request: chunk arrival times and the server's token count, filled into result."""
    start_gate.wait()
    t0 = time.perf_counter()
    result["t_start"] = t0
    chunks, completion = [], None
    try:
        with post(base, token, payload) as r:
            for raw in r:
                line = raw.decode("utf-8", "replace").strip()
                if not line.startswith("data:") or line == "data: [DONE]":
                    continue
                msg = json.loads(line[5:])
                if msg.get("usage"):
                    completion = msg["usage"].get("completion_tokens")
                for ch in msg.get("choices") or []:
                    if (ch.get("delta") or {}).get("content"):
                        chunks.append(time.perf_counter())
    except (urllib.error.URLError, http.client.HTTPException, TimeoutError, OSError, ValueError) as e:
        result["error"] = f"{type(e).__name__}: {e}"
    result["t_end"] = time.perf_counter()
    result["chunks"] = chunks
    result["completion_tokens"] = completion if completion is not None else len(chunks)


def stream_stats(res: dict) -> dict:
    chunks = res.get("chunks") or []
    out = {"error": res.get("error"), "completion_tokens": res.get("completion_tokens"), "chunks": len(chunks)}
    if not chunks:
        return out
    out["ttft_s"] = round(chunks[0] - res["t_start"], 3)
    after = chunks[-1] - chunks[0]
    tokens_after = max(0, res["completion_tokens"] - 1)
    out["decode_tps"] = round(tokens_after / after, 1) if after > 0 else None
    return out


def floor_tps(res: dict, lo: float, hi: float) -> float | None:
    """The slowest tok/s over whole 1 s windows inside [lo, hi). A chunk counts as tokens/chunks tokens, since a
    drafted window can arrive as one chunk carrying several tokens."""
    chunks = res.get("chunks") or []
    if not chunks or hi - lo < 1:
        return None
    per_chunk = res["completion_tokens"] / len(chunks)
    rates = []
    w = lo
    while w + 1 <= hi:
        n = sum(1 for t in chunks if w <= t < w + 1)
        rates.append(n * per_chunk)
        w += 1
    return round(min(rates), 1)


def during_read(res: dict, lo: float, hi: float) -> dict:
    """A writer's mean tok/s inside [lo, hi) and its longest stop there (the widest gap between chunks, the window's
    edges included)."""
    chunks = res.get("chunks") or []
    if not chunks or hi <= lo:
        return {}
    per_chunk = res["completion_tokens"] / len(chunks)
    inside = [t for t in chunks if lo <= t < hi]
    edges = [lo, *inside, hi]
    return {"mean_tps_during_read": round(len(inside) * per_chunk / (hi - lo), 1),
            "longest_stop_s": round(max(b - a for a, b in zip(edges, edges[1:])), 2)}


def warm_up(base, model, token):
    with post(base, token, body(model, 200, 0, "Reply with OK.", 32, False)) as r:
        json.load(r)


def one_run(args, n_streams: int, rnd: str, jsonl: Path):
    seed_base = time.time_ns() // 1000  # fresh prompts on every run, so no slot's cache serves a later one
    gate = threading.Event()
    writer_tokens = args.reader_writer_tokens if args.reader else args.max_tokens
    results = [{} for _ in range(n_streams)]
    threads = [threading.Thread(target=run_stream, args=(
        args.base_url, args.token, body(args.model, args.prompt_tokens, seed_base + i + 1, CODE_TASK, writer_tokens, True),
        gate, results[i])) for i in range(n_streams)]
    reader = {}
    reader_gate = threading.Event()
    if args.reader:
        threads.append(threading.Thread(target=run_stream, args=(
            args.base_url, args.token, body(args.model, args.reader_tokens, seed_base + 99, READER_TASK, 1, True),
            reader_gate, reader)))
    for t in threads:
        t.start()
    gate.set()
    if args.reader:
        time.sleep(args.reader_delay)
        reader_gate.set()
    for t in threads:
        t.join()

    common = {"stamp": time.strftime("%Y-%m-%dT%H:%M:%S"), "arm": args.arm, "model": args.model, "streams": n_streams,
              "round": rnd, "reader": args.reader}
    rows = []
    read_end = 0.0
    if args.reader:
        rs = stream_stats(reader)
        read_end = (reader.get("chunks") or [reader["t_end"]])[0]
        rows.append({**common, "role": "reader", **rs, "read_s": round(read_end - reader["t_start"], 2)})
    for i, res in enumerate(results):
        row = {**common, "role": "writer", "stream": i, **stream_stats(res)}
        if args.reader:
            hi = min(read_end, res["t_end"])
            row["floor_tps_during_read"] = floor_tps(res, reader["t_start"], hi)
            row.update(during_read(res, reader["t_start"], hi))
        rows.append(row)
    writers = [r for r in rows if r["role"] == "writer"]
    tps = [r["decode_tps"] for r in writers if r.get("decode_tps")]
    rows.append({**common, "role": "total", "decode_tps": round(sum(tps), 1) if len(tps) == n_streams else None,
                 "per_stream_median_tps": statistics.median(tps) if tps else None,
                 "errors": sum(1 for r in writers if r.get("error"))})
    with jsonl.open("a", encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r) + "\n")
    print(json.dumps(rows[-1]), flush=True)


def summarize(jsonl: Path) -> str:
    rows = [json.loads(line) for line in jsonl.read_text(encoding="utf-8").splitlines() if line.strip()]
    groups: dict[tuple, list] = {}
    for r in rows:
        groups.setdefault((r["arm"], r["reader"], r["streams"]), []).append(r)

    def med(xs):
        xs = [x for x in xs if x is not None]
        return round(statistics.median(xs), 1) if xs else None

    lines = [f"bench-concurrent summary of {jsonl.name}",
             f"{'arm':<24} {'reader':<6} {'streams':>7} {'rounds':>6} {'per-stream tok/s':>16} {'total tok/s':>11}"
             f" {'ttft s':>7} {'floor tok/s':>11} {'read tok/s':>10} {'stop s':>6} {'errors':>6}"]
    for (arm, reader, n), g in sorted(groups.items(), key=lambda kv: (kv[0][0], kv[0][1], kv[0][2])):
        totals = [r for r in g if r["role"] == "total"]
        writers = [r for r in g if r["role"] == "writer"]
        rounds = sorted({r["round"] for r in writers})
        floors = []
        for rnd in rounds:
            fl = [r["floor_tps_during_read"] for r in writers if r["round"] == rnd and r.get("floor_tps_during_read") is not None]
            floors.append(min(fl) if fl else None)
        ttft = [med([w.get("ttft_s") for w in writers if w["round"] == rnd]) for rnd in rounds]
        during = [med([w.get("mean_tps_during_read") for w in writers if w["round"] == rnd]) for rnd in rounds]
        stops = [max((w["longest_stop_s"] for w in writers if w["round"] == rnd and w.get("longest_stop_s") is not None), default=None)
                 for rnd in rounds]
        lines.append(f"{arm:<24} {str(reader):<6} {n:>7} {len(totals):>6} {str(med([t['per_stream_median_tps'] for t in totals])):>16}"
                     f" {str(med([t['decode_tps'] for t in totals])):>11} {str(med(ttft)):>7}"
                     f" {str(med(floors) if reader else '-'):>11} {str(med(during) if reader else '-'):>10}"
                     f" {str(med(stops) if reader else '-'):>6} {sum(t['errors'] for t in totals):>6}")
    return "\n".join(lines) + "\n"


def main():
    global CHARS_PER_TOKEN
    ap = argparse.ArgumentParser(description=(__doc__ or "").splitlines()[0])
    ap.add_argument("base_url")
    ap.add_argument("model")
    ap.add_argument("--streams", default="1,2,3")
    ap.add_argument("--rounds", type=int, default=3)
    ap.add_argument("--arm", default="default")
    ap.add_argument("--reader", action="store_true")
    ap.add_argument("--prompt-tokens", type=int, default=2000)
    ap.add_argument("--max-tokens", type=int, default=512)
    ap.add_argument("--reader-tokens", type=int, default=50000)
    ap.add_argument("--reader-delay", type=float, default=5.0)
    ap.add_argument("--reader-writer-tokens", type=int, default=4096)
    ap.add_argument("--jsonl", type=Path)
    ap.add_argument("--token", help="Bearer token (the front door's logs\\switchboard-token)")
    args = ap.parse_args()
    args.base_url = args.base_url.rstrip("/")

    jsonl = args.jsonl or Path(__file__).parent / "logs" / f"bench-concurrent-{time.strftime('%Y%m%d-%H%M')}.jsonl"
    jsonl.parent.mkdir(parents=True, exist_ok=True)
    CHARS_PER_TOKEN = calibrate(args.base_url, args.model, args.token)
    print(f"calibration: {CHARS_PER_TOKEN:.2f} chars/token; rows to {jsonl}", flush=True)
    streams = [int(s) for s in args.streams.split(",")]
    call = time.strftime("%H%M%S")  # rounds from separate calls into one --jsonl stay apart
    for rnd in range(1, args.rounds + 1):
        for n in streams:
            warm_up(args.base_url, args.model, args.token)
            one_run(args, n, f"{call}-{rnd}", jsonl)
    report = summarize(jsonl)
    jsonl.with_suffix(".txt").write_text(report, encoding="utf-8")
    print(report)


if __name__ == "__main__":
    main()
