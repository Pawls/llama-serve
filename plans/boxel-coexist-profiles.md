# Plan: profiles that run beside BoxelBuilder

> **Why:** BoxelBuilder lanes run almost all the time, and their `gl` test tier opens OpenGL contexts on GPU 0 only
> (1.5 GB at `-n 1`, 2.5 GB at `-n 4`; README § Flash-Next IQ3_XXS with room on GPU 0). Most models leave GPU 0 with
> 0.9 to 1.6 GB free, so a lane cannot start its tests. Only `iq3_xxs-gpu0room` and the GPU-1-only entries
> clearly pass today; Swift IQ3_S (3.1 GB by its start log) passes for one lane.
>
> **Done means:** the finder's GPU 0 column and filter (shipped in the PR that adds this plan) are backed by measured
> figures for every entry, and each model family Paul uses has at least one profile that leaves 2.5 GB free on GPU 0
> with BoxelBuilder running, at no more than the speed cost of `iq3_xxs-gpu0room` (about 12% on code).
>
> **Review focus:** a free figure taken while BoxelBuilder ran, so a lane's own VRAM hides the model's footprint
> (M1 box) · a spill on GPU 1 from moving load onto it (P1/P2 boxes) · a new profile missing from a client's list
> (P-slices' client box).
>
> **Next:** M1 — write the measured GPU 0 figures into `model-catalog.json` (taken 2026-12-18; Q1 waits on its PR and
> Paul's frame-rate check)
>
> **Branch:** `feat/qwen4-q6-par3` (Q1); the others not cut yet
>
> **Flow:** lean

- [Q1 — Qwen4 Q6_K_XL with 3 slots and room on GPU 0](#q1)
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

## Q1 — Qwen4 Q6_K_XL with 3 slots and room on GPU 0 · Opus 5.5 / high {#q1}

**Status:** measured 2026-12-18, every box but Paul's frame-rate check ticked; its PR waits for the merge.
**Touches:** `F:\AI\Strata-data\models\qwen4-ud-q6_k_xl`, `F:\AI\strata\terminal\strata-qwen4-35b-a3b-q6-par3.json` and
`run-*.bat` (untracked there), `tray/LlamaTray.cs` (`StrataSizes`), `model-catalog.json`, AGENTS.md, README, client files
through the sync scripts
**Ruling:** kept at 3 × 393,216. Why: at 524,288 GPU 0 had 3,583 MiB free before any request, under the 4,096 bar; at
393,216 it has 4,207 after a 122k request. It reaches 3,755 after three streams at once, which the catalog row
carries. If wrong: set `--max-context` back to 524288 in the config, for about 620 MiB of GPU 0.
**After:** none (does not wait for M1)
**Seam:** `start-strata.ps1 -Model qwen4-35b-a3b-q6-par3`, then `nvidia-smi` and the bench scripts; `.\test-model-finder.ps1`.

Why Q6 and not a Q8 reserve: the room comes from smaller weights, so every expert stays in VRAM and the speed does not
depend on a CPU the game and the `gl` workers also load. Strata's probe against BF16 (`qwen4_family.py`, `GGUF_QUANTS`):
Q8_K_XL 97.97% same top token, KL 0.0120; Q6_K_XL 97.83%, 0.0122. The trunk is 8.6 GiB smaller (29.54 against 38.81 GB),
about 4.3 GiB per card, so GPU 0 should keep 4-5.5 GB (estimate; the Q8 3-slot start of 2026-12-17 left 1,800 MiB).
A slot costs 0.36 GiB of VRAM per card at 262K and 0.64 at 512K, and 2.58 GiB of pinned RAM per 262K.

The config is `strata-qwen4-35b-a3b-q8-par3.json` with the Q6 paths, `--max-context 393216` (524288 was tried first), same model id
(`qwen4-35b-a3b-ud-q4_k_xl`), reader pinned to GPU 1, `"layer_split": "20"` (card order 0,1: `--vram-reserve-mib` is
GPU 0's reserve).

- [x] Shard 1 downloaded at Strata's pinned revision, SHA-256 `078773c0...7b8d` as in `GGUF_QUANTS`; shard 2,
  `mmproj-BF16.gguf` and `mtp-rt` hardlinked from `qwen4-ud-q8_k_xl`; trunk view and pack made with
  `setup.qwen4_gguf_prepare` (CPU only: a `setup.py --family` run would test-start the engine); shard 1 deleted after.
- [x] Catalog row, tray item, `.\test-model-finder.ps1` green (red first: the new config has no row).
- [x] First load (Paul's go): no `LOW` line, all 10,240 experts in VRAM, `nvidia-smi` GPU 0 free at or above 4,096 MiB
  after a 128k request. Below that, `--max-context 393216` and measure again; report the figure kept.
- [x] Tool calls 3/3, screenshot test 22+/24, `bench-needle.py` near the size's context found (386,630 tokens at 393,216).
- [x] `bench-concurrent.py --streams 1,2,3` with `--reader`, against the Q8 3-slot size in the same window (interleaved
  rounds); `logs\hold_vram.py` holding 2,560 MiB on GPU 0 costs no more than 5% on one stream.
- [x] Clients list it (opencode through `sync-opencode.ps1`; Pi and VS Code share the Qwen4 id and follow
  `sync-strata-size.ps1`), README section with the dated figures, AGENTS.md § Strata.
- [ ] Not automatable here: the game's frame rate with the Godot editor and Firefox open while the model writes (GPU 0
  still runs layers 0-19). Paul's check.

Cancel if GPU 0 keeps under 2,560 MiB at 3 × 393,216, or one stream runs more than 10% under the Q8 3-slot size.

## M1 — Measure GPU 0 free per entry · Sonnet 5.5 / medium {#m1}

**Status:** figures taken 2026-12-18 (table below), rows not written yet; `unsloth-ud-q4_k_xl` is not measured.
**Note (from Q1):** both Qwen4 Unsloth 3-slot rows are measured. A start log is no guide to the room in use: the Q8 3-slot size
logs 1,462-1,500 MiB and falls to 941 once three streams have run, and Q6's falls from 4,207 to 3,755. A single 128k request does not
show that drop, so give the 3-slot sizes a `bench-concurrent.py` round as well.
**Touches:** `model-catalog.json` (`gpu0Free` rows), README
**After:** none
**Seam:** the finder's GPU 0 column (`model-catalog.ps1` output).

Measured 2026-12-18 by `nvidia-smi`, desktop only beside the model (GPU 0 free with nothing loaded: 22,771 MiB), no
BoxelBuilder lane running. "Lowest" is the lowest free reading during and after a 117k-134k-token request, on Strata also after one
`bench-concurrent.py` round (`logs\m1-gpu0-free.tsv`, driver `logs\m1_gpu0_free.sh`). No router load was degraded, and
every request found its hidden code.

| Entry | GPU 0 after load, MiB | GPU 0 lowest, MiB | GPU 1 lowest, MiB |
|---|---|---|---|
| `qwen3.8-27b` | 7,321 | 7,294 | 3,449 |
| `qwen3.8-27b-dflash2` | 6,478 | 6,424 | 4,439 |
| `swift-qwen3.8-27b-dflash2` | 5,595 | 5,535 | 5,095 |
| `qwen3.8-27b-nopreserve` | 7,324 | 7,303 | 3,449 |
| `qwen3.8-fable-q5` | 7,490 | 7,465 | 2,931 |
| `qwen3-coder-30b` | 5,223 | 5,188 | 5,251 |
| `qwen3-coder-30b-dflash` | 2,410 | 2,379 | 2,783 |
| `ornith-35b` | 9,402 | 9,370 | 7,845 |
| `swift-iq3_s` | 2,557 | 2,518 | 1,982 |
| `iq3_xxs` | 786 | 743 | 1,976 |
| `iq3_xxs-gpu0room` | 3,476 | 3,429 | 1,976 |
| `qwen4-35b-a3b-custom-ud-q8-k-xl` | 963 | 923 | 1,940 |
| `qwen4-35b-a3b-custom-swift-q8-k-xl` | 962 | 922 | 1,940 |
| `qwen4-35b-a3b-custom-abliterated-q8-k-xl` | 958 | 917 | 1,936 |
| `qwen4-35b-a3b-swift-q8-par3` | 1,571 | 1,268 | 846 |
| `inkling2-mini-q8` | 8,033 | 8,019 | 1,853 |

- [ ] For each entry with a `gpu0Free` estimate, router preset and two-GPU ninfer profile: load it, wait for health,
  record `nvidia-smi --query-gpu=memory.free` for GPU 0 with the desktop only and after one 128k request; write the latter as `mib` (drop `estimate`) with a dated note.
- [x] Check `Select-String logs\server.log 'retrying without pipeline'` after each router load; a hit invalidates it.
- [ ] `.\test-model-finder.ps1` passes; the finder shows no dash for a router preset.

## P1 — Qwen4 Q8 and others with room on GPU 0 · Opus 5.5 / high {#p1}

**Status:** not started. **After:** M1.
**Touches:** `F:\AI\strata\terminal\strata-qwen4-*.json` (hand keys, untracked there), `sync-opencode.ps1`, client lists
**Seam:** `nvidia-smi` after load, `bench-depth.ps1`.

The recipe that worked for Flash-Next: `--vram-reserve-later-mib` 1310 to 7040 (about 5.6 GB more; a card with room keeps its
own 3 GiB of prompt buffers, so much of the reserve does not stay free) plus `"env": {"STRATA_VRAM_FREE": "device"}`
(README: untested on Qwen4). Qwen4 Q8 sits at about 1.56 GB free after load, Flash-Next IQ3_XXS at 1.4. The 3-slot sizes
use `"layer_split": "20"`, which keeps the card order 0,1: there `--vram-reserve-mib` is the desktop card's reserve and
`--vram-reserve-later-mib` GPU 1's; check which card moved in `nvidia-smi`.

- [ ] A `-gpu0room` variant of Qwen4 Q8 (one-slot) leaving at least 2.5 GB on GPU 0: model id shared with the stock one,
  `nvidia-smi` GPU 0 free at or above 2,560 MiB after a 128k request, tool calls 3/3, `bench-depth.ps1` code speed
  no more than 12% under stock, no `LOW` line.
- [ ] Same for the 3-slot Q8 (measured 2026-12-18: GPU 0 has 1,565 MiB free after load and 941 after three streams; GPU 1 1,146 and
  524). Q1's Q6 3-slot size may be enough: ask Paul before building this one.
- [ ] Each variant: a `model-catalog.json` row with `gpu0Free`, a tray item (`StrataSizes`), and entries in Pi, VS Code,
  opencode (`sync-opencode.ps1`) and Hermes, per AGENTS.md.

## P2 — Router presets that leave GPU 0 alone · Opus 5.5 / high {#p2}

**Status:** not started. **After:** M1.
**Note (from Q1):** seven of the eight two-GPU router presets already leave 5.2 to 9.4 GB of GPU 0 free (M1's table), far over
the 2.5 GB goal; only `qwen3-coder-30b-dflash` misses it, at 2,379 MiB. Ask Paul whether this slice is still wanted.
**Touches:** `presets.ini`, `~\.pi\agent\models.json`, `chatLanguageModels.json`
**Seam:** `test-tool-calls.ps1 -Model <name>`, `nvidia-smi` after load.

A router preset with `device = CUDA1` fits only if weights plus a 262K KV (minimum, see memory) fit in 24 GB.
Candidates: a Qwen3.8-27B or Swift DFlash2 lane at q8 KV, and a smaller tensor-split shift (0.35,0.65) for the
two-GPU ones. Measure GPU 1's free memory first; reject anything near 24,576 MiB.

- [ ] One GPU-1-only 27B lane at 262K (Swift DFlash2 first) that loads without spill, tool calls pass, code speed
  recorded against the two-GPU lane; or the measured reason it cannot (and the best tensor-split shift's GPU 0 free).
- [ ] Entry in `model-catalog.json`, Pi `models.json`, VS Code `chatLanguageModels.json`.
