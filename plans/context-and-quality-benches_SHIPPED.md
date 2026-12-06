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
