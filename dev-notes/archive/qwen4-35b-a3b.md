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
> **Next:** none, arc complete (archived 2026-12-05 with the PR that finished Q1)
>
> **Branch:** `feat/qwen4-35b-a3b`

## ~~Q1 — Qwen4 on Strata, Qwen3.6 removed, Inkling decided~~ · Opus 5.5 / high — SHIPPED 2026-12-05 {#q1}

Qwen4-35B-A3B runs on Strata (UD-Q8_K_XL on both GPUs and UD-Q4_K_XL on GPU 1, both 1M), Qwen3.6 is gone, and
Inkling is down to Swift and Q8 on ninfer. Body, boxes and notes: [qwen4-35b-a3b_SHIPPED.md](./qwen4-35b-a3b_SHIPPED.md#q1).
