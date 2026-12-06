# Shipped slices of [context-and-quality-benches.md](./context-and-quality-benches.md)

### A4 — Qwen3.8-27B on ninfer-all {#a4}

**Status:** shipped 2026-12-06 (PR #47), adopted by Paul; measured on ninfer-all `2026-12-06.2` (README.md § Qwen3.8-27B on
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
- [x] PR opened and its review answered (PR #47, merged 2026-12-06).

**Strike when:** the call is recorded and, if adopted, live.

### A5 — Swift Inkling 2 Mini beside the base model {#a5}

**Status:** shipped 2026-12-03 (PR #40, branch `feat/swift-inkling`). Paul asked to switch to ukisai's fine-tune,
which thinks less, and approved the 14 GB download, the ninfer-all 2026-12-03.1 install and the GPU time that day.
**Ruling (2026-12-05):** the base model's tool-call check on 2026-12-03.1 is moot: that profile was deleted that day.

**Touches:** `start-ninfer.ps1`, `model-sources.ps1`, `sync-opencode.ps1`, `model-catalog.json`,
[tray/LlamaTray.cs](../../tray/LlamaTray.cs), README.md, AGENTS.md, the client configs, GPU 1 · **After:** none ·
**Seam:** `Get-NinferProfiles` for the parser; ninfer-serve's `/v1/chat/completions` on :8412 for the model

- [x] `Swift-Inkling-2-Mini-IQ4_XS.gguf` converted on the CPU with the base model's drafters and vision tower.
- [x] ninfer-all 2026-12-03.1 installed beside 2026-12-01.4 (the base model's tool-call check on it: moot, see the
      ruling above).
- [x] Profile `inkling2-mini-swift` starts on GPU 1 at 262,144 tokens with vision, without a VRAM spill, and passes
      `test-tool-calls.ps1` 3/3.
- [x] `bench-depth.ps1` numbers against the base on the same build (one round each; interleaved rounds are A3's).
- [x] A3's 50-task set on both models at `high` and `max`, one round: solved tasks, thinking tokens, seconds.
- [x] The profile is in the tray, the catalog, and the Pi, VS Code, Hermes and opencode configs.
- [x] PR opened and its review answered (PR #40, merged 2026-12-03).

**Strike when:** the profile is live, or dropped with its numbers in README.md.

### A3 — Swift Inkling 2 Mini's answer quality on the 50-task set {#a3}

**Status:** shipped 2026-12-06 (README.md only, committed to `main`). 89/90 math and 58/60 code over three rounds at `xhigh` on ninfer-all 2026-12-06.2, 686 s per round against Swift 1.5's 948 s; the set saturates (README.md § Swift Inkling 2 Mini, "Answer quality against Swift 1.5").

**Status:** not started. **Note (from A5):** the effort check passes on ninfer-all 2026-12-03.1, and one round at `high`
and `max` ran on 2026-12-03 for the base and Swift Inkling ([README.md](../../README.md#swift-inkling-2-mini-measured-2026-12-03));
the base solved 49 and 50 of 50, so the set will saturate. **Note (2026-12-05):** the base model is deleted, so
what remains is three rounds of Swift Inkling at `xhigh` (the effort Swift 1.5's bar used). Swift 1.5 IQ3_S set the bar on
2026-11-13: 90/90 math and 60/60 code over three rounds at xhigh, 948 s per 50-task round, median 347 thinking
tokens ([README.md](../../README.md#swift-15-iq3_s-against-unsloth-31-ud-iq3_xxs-measured-2026-11-13)).

**Touches:** `bench-thinking.ps1` (only if the effort check below fails), README.md, GPU 1 · **After:** none (A2
changes only context; run A3 on the profile `start-ninfer.ps1` serves at the time and name it) ·
**Seam:** `bench-thinking.ps1` against :8412

- [x] Effort reaches the model: `bench-thinking.ps1 -Model inkling-2-mini-swift -BaseUrl http://127.0.0.1:8412 -Arms
      off -Set math -Limit 2` once at `-Effort low` and once at `xhigh`. Pass: `reasoning_content` is non-empty
      and the xhigh median thinking tokens are higher. The script sends effort only as
      `chat_template_kwargs.reasoning_effort` (line 104); if this fails, also send a top-level
      `reasoning_effort = $Effort` in the same body (ninfer-all reads that one), commit, and rerun the check.
- [x] Three rounds of `bench-thinking.ps1 -Model inkling-2-mini-swift -BaseUrl http://127.0.0.1:8412 -Arms off
      -Effort xhigh` (20 HumanEval, 30 MATH, 32,768-token cap), the server restarted before each round, then one
      short warm-up reply.
- [x] README.md gets a row in Swift's table shape: solved math / code, wall s per task and per round, thinking
      tokens, with the GPU, profile, undervolt and date.
- [x] Saturation: if Inkling also solves all 90 math and 60 code over the three rounds, README.md says the set cannot separate the two
      and that only time and thinking tokens compare. Proposing a harder set is a new plan, not this slice.
- [x] PR opened (only if `bench-thinking.ps1` changed; otherwise commit README.md to `main`).

**Strike when:** the row is in README.md.

### A2 — Swift Inkling 2 Mini and Inkling Q8 with the `rk8v4` cache: more context in the same memory · Sonnet 5.5 / medium — SHIPPED 2026-12-06 {#a2}

**Status:** shipped 2026-12-06 (PR #48); measured 2026-12-06 on ninfer-all `2026-12-06.2`, **adopted for both profiles** (README.md § The `rk8v4`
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

**Touches:** [ninfer-profiles.json](../../ninfer-profiles.json) (context, labels), README.md,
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
- [x] Decision for Paul, as a hitl `choose` task with the numbers: adopt `rk8v4` for one profile, both, or
      neither. The cost is a cache format the model was not trained with. (**Both**, 2026-12-06.)
- [x] Adopted: `start-ninfer.ps1` passes `--kv-dtype rk8v4` for those profiles with the new contexts; tray labels
      and the four client configs updated; each profile restarted through `start-ninfer.ps1` and its tool calls
      rechecked. Dropped: README.md records the numbers and the reason. (2026-12-06 through `start-ninfer.ps1`:
      Swift 360,448 rk8v4 `free 566.0 MiB`, Q8 688,128 `free 1.10 GiB`, tool calls 3/3 each; the MXFP8 `.pfx`
      caches did not restore, as expected.)
- [x] PR opened and its review answered.

**Struck when:** Paul's call is recorded and, if adopted, live.
