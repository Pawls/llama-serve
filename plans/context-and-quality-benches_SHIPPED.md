# Shipped slices of [context-and-quality-benches.md](./context-and-quality-benches.md)

### A5 — Swift Inkling 2 Mini beside the base model {#a5}

**Status:** shipped 2026-12-03 (PR #40, branch `feat/swift-inkling`). Paul asked to switch to ukisai's fine-tune,
which thinks less, and approved the 14 GB download, the ninfer-all 2026-12-03.1 install and the GPU time that day.
**Ruling (2026-12-05):** the base model's tool-call check on 2026-12-03.1 is moot: that profile was deleted that day.

**Touches:** `start-ninfer.ps1`, `model-sources.ps1`, `sync-opencode.ps1`, `model-catalog.json`,
[tray/LlamaTray.cs](../tray/LlamaTray.cs), README.md, AGENTS.md, the client configs, GPU 1 · **After:** none ·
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
and `max` ran on 2026-12-03 for the base and Swift Inkling ([README.md](../README.md#swift-inkling-2-mini-measured-2026-12-03));
the base solved 49 and 50 of 50, so the set will saturate. **Note (2026-12-05):** the base model is deleted, so
what remains is three rounds of Swift Inkling at `xhigh` (the effort Swift 1.5's bar used). Swift 1.5 IQ3_S set the bar on
2026-11-13: 90/90 math and 60/60 code over three rounds at xhigh, 948 s per 50-task round, median 347 thinking
tokens ([README.md](../README.md#swift-15-iq3_s-against-unsloth-31-ud-iq3_xxs-measured-2026-11-13)).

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
