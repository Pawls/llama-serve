# Shipped slices of [boxel-coexist-profiles.md](./boxel-coexist-profiles.md)

## ~~Q1 — Qwen4 Q6_K_XL with 3 slots and room on GPU 0~~ — SHIPPED 2026-12-18 {#q1}

**Status:** shipped 2026-12-18, PR #75.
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
- [x] Not automatable here: the game with the Godot editor and Firefox open while the model writes (GPU 0 still runs
  layers 0-19). Paul's check, 2026-12-18: it is playable (no frame rate recorded).

Cancel if GPU 0 keeps under 2,560 MiB at 3 × 393,216, or one stream runs more than 10% under the Q8 3-slot size.
