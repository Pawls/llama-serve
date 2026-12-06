# Plan: more context on three models, and Inkling 2 Mini's answer quality

> **Why:** on 2026-11-23 Inkling 2 Mini went from 128K to 256K on one card and 768K on two, because ninfer-all
> 2026-11-23.9 halved its KV cache (MXFP8) and the two-GPU split moved experts off the cache card
> ([README.md](../README.md#ninfer-all-2026-11-239-mxfp8-kv-cache-measured-2026-11-23)). This plan checks where
> the same idea gains context elsewhere, and answers a question nothing here has measured yet: is Inkling 2 Mini as
> good as the models it would replace? Each slice is one bench session that ends in a keep-or-drop call.
>
> **Done means:** every slice has its numbers in README.md (dated, with the hardware and the undervolt stated, per
> [AGENTS.md](../AGENTS.md#working-in-this-repo)), each adopted change is live in its launch file and in every
> client's context setting, and each dropped one says why.
>
> **Review focus:** a context that loads but spills under WDDM (A1, A2: peak `nvidia-smi` box) · client configs
> left at the old context (A1, A2: client box) · a KV format that passes the needle but degrades answers (A1, A2:
> quality box) · a task set too easy to separate two models (A3: saturation box) · an artifact download nobody
> approved (A4: ask box).
>
> **Flow:** lean
>
> **Next:** A2, Swift Inkling 2 Mini and Inkling Q8 with the `rk8v4` cache
>
> **Inkling narrowed (2026-12-05, Paul):** only `inkling2-mini-swift` (GPU 1, 256K) and `inkling2-mini-q8` (both
> GPUs, 512K) remain; the base model's UD-IQ4_XS profiles `inkling2-mini` and `inkling2-mini-2gpu` and their files
> are deleted ([the Qwen4 plan](../dev-notes/archive/qwen4-35b-a3b_SHIPPED.md#q1)). A2 and A3 run on those two.
>
> **Branch:** per slice, `bench/<slice id>-<topic>` off `main` (e.g. `bench/a1-qwen-single-262k`), one PR each

- [~~A1 — `qwen3.8-27b-single` at 262K on GPU 1~~ — CANCELLED 2026-12-05](#a1)
- [A2 — Swift Inkling 2 Mini and Inkling Q8 with the `rk8v4` cache: more context in the same memory](#a2)
- [~~A3 — Swift Inkling 2 Mini's answer quality on the 50-task set~~ — SHIPPED 2026-12-06](#a3)
- [A4 — Qwen3.8-27B on ninfer-all](#a4)
- [~~A5 — Swift Inkling 2 Mini beside the base model~~ — SHIPPED 2026-12-03](#a5)

## Traps

- **Paul starts each slice by hand.** AGENTS.md forbids starting Strata, loading a router model or stopping the
  router unprompted; a session running this plan has that prompt, but it must still run `nvidia-smi` first and
  stop if anything else (ComfyUI, WSL's club-3090 stack, a game) holds either GPU.
- **Every slice ties up the GPUs** (one lane): run them one at a time, in order.
- **A context change touches four places:** the launch file (`presets.ini` or `start-ninfer.ps1`), Pi's
  `~\.pi\agent\models.json` (`contextWindow`; the file holds an API key, never print it), VS Code's
  `%APPDATA%\Code\User\chatLanguageModels.json` (`maxInputTokens` = context − 32,768, as the other entries do),
  and Hermes's `%LOCALAPPDATA%\hermes\config.yaml` (`context_length`). The tray's labels in
  [tray/LlamaTray.cs](../tray/LlamaTray.cs) name the ninfer contexts; after editing, run `install-tray.ps1`
  (it restarts Paul's tray, so say so).
- **`bench-depth.ps1` takes arrays only through `pwsh -c "& ./bench-depth.ps1 ... -Depth 2000,51000"`**:
  through `pwsh -File` an array collapses into one number.
- **The needle script is committed as `bench-needle.py`** (text below, kept identical to the file).
- **Tokens per entry grow with the entry number** (more digits): Qwen took 21.7 at 1,000 entries and 22.8 at
  11,300; Inkling 24.1 at 1,000. Run once with a small count and once mid-way, then aim a few thousand tokens under
  the context; an overshoot is a cheap HTTP 400 (`context_length_exceeded`).

The needle script, committed as `bench-needle.py` (Python 3, standard library only):

```python
"""Hide a code in a long prompt and ask for it back. usage: bench-needle.py <base url> <entries> <model id>"""
import json, random, sys, time, urllib.request, urllib.error

url, n_entries, model = sys.argv[1], int(sys.argv[2]), sys.argv[3]
NEEDLE = "MAGENTA-7193-OTTER"
rng = random.Random(7)
words = ("river market signal copper lantern harvest orbit ledger meadow engine canyon velvet archive thunder "
         "pilgrim quartz harbor falcon garden mirror").split()
lines = [f"Entry {i}: " + " ".join(rng.choice(words) for _ in range(12)) + "." for i in range(n_entries)]
lines.insert(int(n_entries * 0.37), f"Note: the vault access code is {NEEDLE}.")
prompt = "\n".join(lines) + "\n\nWhat is the vault access code mentioned in the notes above? Reply with the code only."
body = {"model": model, "max_tokens": 2048, "messages": [{"role": "user", "content": prompt}], "reasoning_effort": "low"}
req = urllib.request.Request(url + "/v1/chat/completions", json.dumps(body).encode(), {"Content-Type": "application/json"})
opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))  # the system proxy hangs long requests
start = time.time()
try:
    reply = json.load(opener.open(req, timeout=3600))
except urllib.error.HTTPError as e:
    sys.exit(f"HTTP {e.code} {e.read()[:500]!r}")
except (urllib.error.URLError, TimeoutError) as e:
    sys.exit(f"no reply from {url}: {e}")
content = reply["choices"][0]["message"].get("content") or ""
print("secs", round(time.time() - start, 1), "prompt_tokens", reply.get("usage", {}).get("prompt_tokens"))
found = NEEDLE in content
print("found" if found else "MISSED", repr(content[:200]))
sys.exit(0 if found else 1)
```

### ~~A1 — `qwen3.8-27b-single` at 262K on GPU 1~~ — CANCELLED 2026-12-05 {#a1}

The preset was removed on 2026-12-05 (Paul: a text-only lane goes when a lane with images does its job), so there
is nothing to extend. Its bench plan was never started.

### A2 — Swift Inkling 2 Mini and Inkling Q8 with the `rk8v4` cache: more context in the same memory · Sonnet 5.5 / medium {#a2}

**Status:** measured 2026-12-06 on ninfer-all `2026-12-06.2`, **waiting on Paul's call** (README.md § The `rk8v4`
cache on ninfer-all): Swift 360,448 on one card (566 MiB free), Q8 688,128 on two (1.10 GiB free); both needles
found, tool calls 3/3, speed level with MXFP8. ninfer-all's own table
([docs/inkling2.md § KV cache](https://github.com/iamwavecut/ninfer-all/blob/master/docs/inkling2.md)) measures
`rk8v4` at 12.75 KiB a token and mean NLL +0.013% over 67,977 WikiText tokens, against MXFP8's 16.5 KiB and
+0.024%: smaller and no worse there. MXFP8 stays the default because the release was trained with it, and WikiText
NLL says nothing about retrieval at depth, so the needle and the tool calls decide.

- **Note (from the 2026-11-23 session):** 1M on two GPUs with `rk8v4` and split 1,7 started with 282 MiB free,
  too tight. The current profiles start with 536 MiB free (one card, 256K) and 1.02 GiB free (two cards, 768K).
  Arithmetic, not measured: the memory 256K takes at MXFP8 holds ~330K at `rk8v4`, and 768K's holds ~990K.
- **Note (2026-12-05):** the two-card profile left is Q8 (`inkling2-mini-q8`, split 1,3, 512K at MXFP8); its
  memory holds ~660K at `rk8v4` (arithmetic, not measured). The one-card profile is Swift (same file layout and
  context as the deleted base profile, so the one-card sizes below stand).

**Touches:** [ninfer-profiles.json](../ninfer-profiles.json) (context, labels), README.md,
the four client configs, GPU 1 and GPU 0 · **After:** A1 (for `bench-needle.py`) · **Seam:** ninfer-serve's
`/v1/chat/completions` on :8412

- [x] One card: start by hand with `--kv-dtype rk8v4` at `--max-context` 344064, then 327680 if that fails
      (same flags as `start-ninfer.ps1`'s `inkling2-mini-swift` profile otherwise). Take the largest that starts
      with at least 500 MiB free in the start log.
- [x] Two cards, the Q8 profile's flags (`--devices 1,0 --tensor-parallel --tensor-split 1,3`): 655360, then
      622592. Take the largest that starts with at least 1.0 GiB free.
- [x] For each passing size: `bench-needle.py` at the largest entry count under its context minus 4,000 tokens.
      Pass: found, and GPU 1 peaks at or under 23,500 MiB.
- [x] Quality on each passing size: `test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8412 -Model <id>` 3/3, and
      `bench-depth.ps1 -BaseUrl http://127.0.0.1:8412 -Model <id> -Depth 2000,51000` within 5% of the README's
      MXFP8 rows (a slower cache format costs context its speed).
- [ ] Decision for Paul, as a hitl `choose` task with the numbers: adopt `rk8v4` for one profile, both, or
      neither. The cost is a cache format the model was not trained with.
- [ ] Adopted: `start-ninfer.ps1` passes `--kv-dtype rk8v4` for those profiles with the new contexts; tray labels
      and the four client configs updated; each profile restarted through `start-ninfer.ps1` and its tool calls
      rechecked. Dropped: README.md records the numbers and the reason.
- [ ] PR opened and its review answered.

**Strike when:** Paul's call is recorded and, if adopted, live.

### ~~A3 — Swift Inkling 2 Mini's answer quality on the 50-task set~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-06 {#a3}

Row in README.md (2026-12-06). Body: [context-and-quality-benches_SHIPPED.md](./context-and-quality-benches_SHIPPED.md#a3).

### A4 — Qwen3.8-27B on ninfer-all · Opus 5.5 / medium {#a4}

**Status:** measured 2026-12-06 on ninfer-all `2026-12-06.2`; **waiting on Paul's call** (README.md § Qwen3.8-27B on
ninfer-all 2026-12-06.2). Answers: the installed artifact loads as it is (no download); ninfer-all's recipe is
`configs\qwen3.8-27b-dflash2.ini` (rk4v4, DFlash2; `rk8v4` holds less); `--tensor-parallel` and `--devices` stages
do split Qwen3.5-core models (dense included), but one card already holds 262,144, the model's trained context, so
two cards were not tried. With `--draft-tokens 7` it matches v0.18.0's code speed at 262K (v0.18.0: 188K); prose is
2-6% slower.

- **Note (from the Qwen4 plan, archived 2026-12-05):** ninfer-all `2026-12-05.1` also runs Qwen4-35B-A3B; its
  n-gram tables are Strata's shard 2 files byte for byte, so only the `.ninfer` model would need downloading (ask
  Paul first). That build was deleted with the other unused ones on 2026-12-05; its archive is in
  `F:\AI\ninfer-3090\_download\2026-12-05.1`, and A4 needs a build at least that new anyway. **Since 2026-12-06
  ninfer-all `2026-12-06.2` is installed** (`$InklingBuild`), so A4 runs on it with nothing to unpack. Also left from that
  plan: `F:\AI\Strata-data\models\qwen4-35b-a3b\Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf` (25 GB) was only the
  conversion's input, but setup lists it, so deleting it may make an update fetch it again (unchecked).

**Touches:** `start-ninfer.ps1` (the default `qwen38-27b` profile), README.md, the four client configs, GPU 1 and
GPU 0 · **After:** A1 (for `bench-needle.py`) · **Seam:** ninfer-serve's `/v1/chat/completions` on :8412

- [x] Read ninfer-all's docs for Qwen3.8-27B: artifact version, `--kv-dtype` choices, whether two GPUs apply.
      Record the answers under this slice's Status.
- [x] If it needs a new artifact download: ask Paul first (hitl `choose`, with size and disk free on F:). If he
      declines, strike the slice as dropped. (Not needed: the installed artifact loads.)
- [x] One card on ninfer-all: the largest `--max-context` up to 262144 with the cache format that ninfer-all's
      table rates best, starting with at least 500 MiB free. Then `bench-depth.ps1 -BaseUrl
      http://127.0.0.1:8412 -Depth 2000,52000,128000` against v0.18.0's README numbers (204 / 171 / 146 code on
      2026-10-18).
- [x] Two cards, only if the docs say a dense model splits: 262144 with an 8-bit cache, same checks. (Skipped:
      one card holds 262,144.)
- [x] For the arm kept: `bench-needle.py` near full context found, `test-tool-calls.ps1 -BaseUrl
      http://127.0.0.1:8412` 3/3, JSON mode parses.
- [x] Keep v0.18.0 unless ninfer-all gives more context at no more than 5% lower decode; Paul decides (hitl
      `choose`). Adopted: `start-ninfer.ps1`, client configs and AGENTS.md's ninfer bullet updated, v0.18.0 kept
      for rollback. Dropped: README.md says why. (**Adopted 2026-12-06**, Paul: +39% context for the prose cost.
      `ninfer-profiles.json` gained `args`, and `"build": "all"` replaced `"inkling"`.)
- [x] Started through `start-ninfer.ps1 -Model qwen38-27b`: capacity line 262,144 with ~620 MiB free, tool calls
      3/3, JSON mode; then each Inkling profile once (their command line moved to the build folder and `args`),
      tool calls 3/3. Paul's go-ahead first: it stops the router. (2026-12-06: Qwen 262,144 rk4v4 `free 622.0 MiB`,
      GPU 1 22,934 MiB, tool calls 3/3, JSON 3/3, every `reasoning_effort` from none to max accepted, its `.pfx`
      written at stop; Swift `free 650.0 MiB` and Q8 `free 1.85 GiB` as before, both caches restored, tool calls
      3/3 each.)
- [ ] PR opened and its review answered.

**Strike when:** the call is recorded and, if adopted, live.

### ~~A5 — Swift Inkling 2 Mini beside the base model~~ · Opus 5.5 / medium — SHIPPED 2026-12-03 {#a5}

Profile `inkling2-mini-swift` live on ninfer-all 2026-12-03.1 (PR #40). Body: [context-and-quality-benches_SHIPPED.md](./context-and-quality-benches_SHIPPED.md#a5).
