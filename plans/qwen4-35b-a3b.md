# Plan: Qwen4-35B-A3B replaces Qwen3.6-35B-A3B, and Inkling 2 Mini if its context holds up

> **Why:** Qwen4-35B-A3B came out on 2026-12-03 and Paul wants it in place of Qwen3.6-35B-A3B and Inkling 2 Mini, at
> the highest context and most accurate quant this PC can run. Its cache is small (10 full-attention layers), so
> Strata can hold UD-Q8_K_XL at 1M context across both GPUs (estimate until the boxes below are ticked).
>
> **Done means:** Qwen4 answers on Strata from the tray and every client, with its context and speed measured;
> Qwen3.6 is gone; Inkling is gone only if Qwen4 holds at least Inkling's context (768K on ninfer, 360K on Strata).
>
> **Review focus:** a context that loads but fails deep in it (needle box) · RAM pressure at 1M (free-RAM box) ·
> the tray or `stop-strata.ps1` not seeing the new engine's processes (handover box) · a client still listing a
> deleted model (client box).
>
> **Flow:** lean
>
> **Next:** Q1
>
> **Branch:** `feat/qwen4-35b-a3b`

## Q1 — Qwen4 on Strata, Qwen3.6 removed, Inkling decided · Opus 5.5 / high {#q1}

**Status:** in progress.
**Touches:** Strata install (outside the repo), `tray/LlamaTray.cs`, `stop-strata.ps1`, `model-catalog.json`,
`presets.ini`, `README.md`, `AGENTS.md`, client configs.
**After:** none
**Seam:** `start-strata.ps1 -Model <size>` and the server on :8411; `test-model-finder.ps1` for the catalog.

- [ ] Strata code on 0.2.27, existing configs unchanged, Qwen4 engine (`strata-q4-lite`) installed.
- [ ] UD-Q8_K_XL installed as a custom build at 1M context, both GPUs, pictures on if the engine reads them.
- [ ] Starts without a `LOW` VRAM line; free VRAM per card and free RAM recorded.
- [ ] Tool calls 3/3 (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`).
- [ ] Reads a test picture correctly. Qwen3.6 and Inkling both read images and Strata 0.2.27 says its app does not yet
      for Qwen4 on NVIDIA, so neither is removed before this passes.
- [ ] Needle found at 300K or deeper, at a depth Inkling also reached; speed at 2K and at depth recorded.
- [ ] Tray item, `stop-strata.ps1` and the tray's engine check see the new engine; a stop frees both cards.
- [ ] Catalog row, Pi, VS Code, Hermes and opencode list it.
- [ ] Qwen3.6 presets, files and client entries removed.
- [ ] Inkling: removed if the context box passed; otherwise kept, with the reason here.
