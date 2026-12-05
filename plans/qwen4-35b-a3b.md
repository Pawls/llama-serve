# Plan: Qwen4-35B-A3B replaces Qwen3.6-35B-A3B, and Inkling 2 Mini if its context holds up

> **Why:** Qwen4-35B-A3B came out on 2026-12-03 and Paul wants it in place of Qwen3.6-35B-A3B and Inkling 2 Mini, at
> the highest context and most accurate quant this PC can run.
>
> **Done means:** Qwen4 answers on Strata from the tray and every client, with its context and speed measured;
> Qwen3.6 is gone; Inkling is gone only if Qwen4 holds a comparable context (Inkling: 768K on ninfer, 360K on Strata).
>
> **Review focus:** a context that loads but fails deep in it (needle box) · RAM pressure at 1M (free-RAM box) ·
> the tray or `stop-strata.ps1` not seeing the new engine's processes (handover box) · a client still listing a
> deleted model (client box).
>
> **Flow:** lean
>
> **Next:** Q1, from its **Note** (clients, tray, cleanup, the Inkling decision, docs, PR)
>
> **Branch:** `feat/qwen4-35b-a3b`

## Q1 — Qwen4 on Strata, Qwen3.6 removed, Inkling decided · Opus 5.5 / high {#q1}

**Status:** in progress. Qwen4 runs on Strata and passes its checks; clients, cleanup and docs are not done.
**Touches:** Strata install (outside the repo), `tray/LlamaTray.cs`, `stop-strata.ps1`, `model-catalog.json`,
`presets.ini`, `README.md`, `AGENTS.md`, client configs.
**After:** none
**Seam:** `start-strata.ps1 -Model <size>` and the server on :8411; `test-model-finder.ps1` for the catalog.

- [x] Strata code on 0.2.27, existing configs unchanged, Qwen4 engine (`strata-q4-lite` 0.1.74) installed.
- [x] UD-Q8_K_XL installed as a custom build at 1M context, both GPUs, pictures and the draft layer on.
- [x] Starts without a `LOW` line: 2,568 / 1,400 MiB of VRAM free, all 10,240 experts in VRAM, ~18 GB of RAM free.
- [x] Tool calls 3/3.
- [x] Reads a test picture correctly (text, shapes, colors), through the CPU picture reader.
- [x] Needle found at 377,083 tokens (96 s) and 798,299 tokens (261 s); peak VRAM 23,472 / 21,010 MiB.
- [x] Needle found at 1,031,496 tokens (388 s). Net tok/s at 2K / 52K / 128K, medians of 5: code 179 / 168 / 154,
      essay 148 / 136 / 128 (`logs\bench-depth-20261204-1814.txt`); peak VRAM 23,742 / 21,010 MiB.
- [x] `stop-strata.ps1` stops the new engine and frees both cards.
- [ ] Tray rebuilt with `install-tray.ps1` (restarts Paul's tray, so say so); the menu item and engine check exercised.
- [x] Catalog row added (`test-model-finder.ps1` passes).
- [ ] Pi, VS Code, Hermes and opencode list Qwen4 and no longer list Qwen3.6.
- [x] Qwen3.6 presets, catalog rows and README table rows removed (on the branch; the router was not restarted).
- [ ] Qwen3.6 model files deleted.
- [ ] Inkling: removed if the decision in the Note goes that way; otherwise kept, with the reason here.
- [ ] README.md and AGENTS.md updated.

**Note (2026-12-04, stopped at the context line):**

- **Results still to copy into README.md:** the boxes above, `logs\qwen4-needle-20261204.txt` and
  `logs\bench-depth-20261204-1814.txt`. Prompts read at 3,000-4,800 tok/s. Strata was left running with Qwen4 loaded
  (it unloads itself when idle); `stop-strata.ps1` stops it.
- **The model id says Q4, the weights are Q8.** `model_name` in
  `F:\AI\strata\terminal\strata-qwen4-35b-a3b-custom-ud-q8-k-xl.json` is `qwen4-35b-a3b-ud-q4_k_xl` on purpose:
  Strata 0.2.27 turns pictures and the draft layer off for a Qwen4 id it does not know (`build_of_model_name` in
  `strata_control\qwen4_family.py`). Display names in clients say UD-Q8_K_XL.
- **Set by hand in that config** (setup wrote a one-GPU config): `gpu` [0, 1], `layer_split` auto, `sampling`,
  `before_load`, `idle_unload_s`, `reasoning_effort`, and in `args` `--vram-reserve-mib 1344`,
  `--vram-reserve-later-mib 1728`, `--conversation-cache-mib 0`, `--resident-experts`. Setup's own version is beside it
  as `.json.setup`. The engine's "past the trained context of 262144" warning is wrong for this model (the GGUF says
  1,048,576), so no rope scaling.
- **Efforts:** Strata's Qwen4 takes off / low / high / xhigh; check what a client's `none` and `medium` do before
  writing the level maps.
- **Disk to free:** `F:\AI\Strata-data\models\qwen4-ud-q8_k_xl\Qwen4-35B-A3B-UD-*-00001-of-00002.gguf` are two names
  for one 40 GB file that only the conversion needed. Keep `trunk40.gguf`, shard 2, `mmproj-BF16.gguf`, `mtp-rt` and the
  expert profile.
- **Qwen3.6 files:** `F:\AI\models\llm\unsloth\Qwen3.6-35B-A3B-GGUF` (42 GB). Searches of `F:\AI` configs and LM Studio
  found no other user of it; the stopped WSL distro was not searched. The HauhauCS Qwen3.6 fine-tune is a separate
  model and stays.
- **Inkling decision.** Paul's condition is met on two GPUs (1.03M against 768K). Not yet known: whether Qwen4 runs on
  GPU 1 alone, which Inkling does at 256K with images. Also, Swift Inkling 2 Mini was added only on 2026-12-03, and
  `plans/context-and-quality-benches.md` (A2, A3) and hitl task #52 still use Inkling. Tell Paul both before deleting
  `F:\AI\ninfer-3090\models\*inkling*` and `F:\AI\Strata-data\models\inkling-2-mini`.
- **Unrelated, found on the way:** `strata-unsloth-ud-q4_k_xl.json` has `--prefill auto`; AGENTS.md says it must be
  put back to 2048 after every update. It was already `auto` before today's.
- `bench-needle.py` is committed here, so A1 in `plans/context-and-quality-benches.md` no longer has to add it.
