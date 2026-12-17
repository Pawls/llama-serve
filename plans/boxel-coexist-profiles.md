# Plan: profiles that run beside BoxelBuilder

> **Why:** BoxelBuilder lanes run almost all the time, and their `gl` test tier opens OpenGL contexts on GPU 0 only
> (1.5 GB at `-n 1`, 2.5 GB at `-n 4`; README § Flash-Next IQ3_XXS with room on GPU 0). Most models leave GPU 0 with
> 0.6 to 1.6 GB free, so a lane cannot start its tests. Only `iq3_xxs-gpu0room`, Swift IQ3_S (3.1 GB by its start
> log) and the GPU-1-only entries clear the bar today.
>
> **Done means:** the finder's GPU 0 column and filter (shipped in the PR that adds this plan) are backed by measured
> figures for every entry, and each model family Paul uses has at least one profile that leaves 2.5 GB free on GPU 0
> with BoxelBuilder running, at no more than the speed cost of `iq3_xxs-gpu0room` (about 12% on code).
>
> **Review focus:** a free figure taken while BoxelBuilder ran, so a lane's own VRAM hides the model's footprint
> (M1 box) · a spill on GPU 1 from moving load onto it (P1/P2 boxes) · a new profile missing from a client's list
> (P-slices' client box).
>
> **Next:** M1 — measure GPU 0 free for every entry (needs both GPUs free of BoxelBuilder; Paul's go-ahead)
>
> **Branch:** not cut yet

- [M1 — Measure GPU 0 free per entry](#m1)
- [P1 — Qwen4 Q8 and Swift IQ3_XXS-class sizes with room](#p1)
- [P2 — Router presets that leave GPU 0 alone](#p2)

## Traps

- **Never load a model while BoxelBuilder lanes run** (AGENTS.md § Strata): every load below waits for Paul to free the
  GPUs (hitl task #96 covers the llama.cpp upgrade benches, which would be the same window).
- A measurement taken with a lane running understates the model's room by the lane's own VRAM; one taken with GPU 0
  idle overstates what a lane sees if Windows or other programs grow later. Take both: `nvidia-smi` GPU 0 used with the
  desktop only, then with one `gl` lane at `-n 4`.
- The engine's `VRAM free with everything loaded` line is an estimate (`iq3_xxs-gpu0room`: 3,999 by the log, 4,556 by
  `nvidia-smi`). Prefer `nvidia-smi` after load and a request through 128k.

## M1 — Measure GPU 0 free per entry · Sonnet 5.5 / medium {#m1}

**Status:** not started; blocked on Paul freeing both GPUs.
**Touches:** `model-catalog.json` (`gpu0Free` rows), README
**After:** none
**Seam:** the finder's GPU 0 column (`model-catalog.ps1` output).

- [ ] For each entry with a `gpu0Free` estimate, router preset and two-GPU ninfer profile: load it, wait for health,
  record `nvidia-smi` GPU 0 used (MiB) idle and after one 128k request; write `24,576 - used` as `mib` with a dated note.
- [ ] Check `Select-String logs\server.log 'retrying without pipeline'` after each router load; a hit invalidates it.
- [ ] `.\test-model-finder.ps1` passes; the finder shows no dash for a router preset.

## P1 — Qwen4 Q8 and others with room on GPU 0 · Opus 5.5 / high {#p1}

**Status:** not started. **After:** M1.
**Touches:** `F:\AI\strata\terminal\strata-qwen4-*.json` (hand keys, untracked there), `sync-opencode.ps1`, client lists
**Seam:** `nvidia-smi` after load, `bench-depth.ps1`.

The recipe that worked for Flash-Next: `--vram-reserve-later-mib` up about 1 to 1.5 GB plus `"env":
{"STRATA_VRAM_FREE": "device"}` (README: untested on Qwen4). Qwen4 Q8 sits at about 1.56 GB free, Flash-Next IQ3_XXS at 1.4.

- [ ] A `-gpu0room` variant of Qwen4 Q8 (one-slot) leaving at least 2.5 GB on GPU 0: model id shared with the stock one,
  `nvidia-smi` GPU 0 free at or above 2,560 MiB after a 128k request, tool calls 3/3, `bench-depth.ps1` code speed
  no more than 15% under stock, no `LOW` line.
- [ ] Same for the 3-slot Q8 (636 MiB free today; may not reach it: report the best figure).
- [ ] Each variant: a `model-catalog.json` row with `gpu0Free`, a tray item (`StrataSizes`), and entries in Pi, VS Code,
  opencode (`sync-opencode.ps1`) and Hermes, per AGENTS.md.

## P2 — Router presets that leave GPU 0 alone · Opus 5.5 / high {#p2}

**Status:** not started. **After:** M1.
**Touches:** `presets.ini`, `~\.pi\agent\models.json`, `chatLanguageModels.json`
**Seam:** `test-tool-calls.ps1 -Model <name>`, `nvidia-smi` after load.

A router preset with `device = CUDA1` fits only if weights plus a 262K KV (minimum, see memory) fit in 24 GB.
Candidates: a Qwen3.8-27B or Swift DFlash2 lane at q8 KV, and a smaller tensor-split shift (0.35,0.65) for the
two-GPU ones. Measure GPU 1's free memory first; reject anything near 24,576 MiB.

- [ ] One GPU-1-only 27B lane at 262K (Swift DFlash2 first) that loads without spill, tool calls pass, code speed
  recorded against the two-GPU lane; or the measured reason it cannot (and the best tensor-split shift's GPU 0 free).
- [ ] Entry in `model-catalog.json`, Pi `models.json`, VS Code `chatLanguageModels.json`.
