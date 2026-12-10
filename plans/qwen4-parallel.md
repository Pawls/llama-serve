# Plan: Qwen4-35B-A3B serving three conversations at once on Strata

> **Why:** Qwen4 keeps a KV cache on only 10 of its 40 layers (about 2.6 GiB per 256K tokens in int8), so three
> 262K conversations cost about what one 1M conversation costs today. Strata's Qwen4 engine runs batch slots
> (`"parallel": N`, `F:\AI\strata\docs\BATCHING.md`, `QWEN4_35B.md` §6-8), so an orchestrator and two implementers
> can each have a slot with no new engine and no vLLM. Paul chose this path over vLLM and a llama.cpp preset on
> 2026-12-06.
>
> **Done means:** a Strata size with 3 slots of 262,144 tokens each starts from the tray and every client, keeps all
> 10,240 experts in VRAM, and has 1/2/3-stream speeds and a prompt-read-beside-decode number in README.md, with Paul's
> keep-or-drop call. The two solo 1M sizes stay as they are; the new size is a third.
>
> **Review focus:** a slot reporting less than 262,144 (C1 `/slots` box) · Windows refusing to page-lock three
> slots' KV (C1 RAM box) · a long prompt stalling the other streams (C2 reader box) · one request alone running
> slower than on the solo size (C2 solo box) · a client or the front door still serializing parallel requests (C3
> parallel-through-front-door box).
>
> **Flow:** lean
>
> **Next:** C1, from its second box: start Q8 with 3 slots and read the start log (needs Paul's go: it loads Strata on
> both GPUs)
>
> **Branch:** `feat/qwen4-parallel`

- [C1 — A Qwen4 size with 3 slots that keeps every expert in VRAM](#c1)
- [C2 — Concurrency bench and the keep-or-drop numbers](#c2)
- [C3 — The new size in the tray, the catalog and every client](#c3)

## Traps

- **No session may start Strata unprompted** (AGENTS.md § Strata). C1 and C2 load models: each run needs Paul's go
  and idle GPUs (`nvidia-smi` first).
- Every Qwen4 config must keep the model id `qwen4-35b-a3b-ud-q4_k_xl`: Strata 0.2.27 turns pictures and the draft
  layer off for a Qwen4 id it does not know (README § Qwen4-35B-A3B on Strata).
- Paul never takes a context below 262,144 (memory `min-context-262k`): if 3 slots do not fit, the fallback is 2
  slots, never smaller slots.

### C1 — A Qwen4 size with 3 slots that keeps every expert in VRAM · Opus 5.5 / medium {#c1}

**Status:** config pair written 2026-12-10; nothing loaded yet. Q8 is tried first because it is the more accurate
build and already holds all 10,240 experts in VRAM with 2,568 / 1,400 MiB free at 1M; three 262K slots may fit in that
room. The Q4 split is built only if Q8 does not fit.
**Touches:** `F:\AI\strata\terminal\strata-qwen4-35b-a3b-q8-par3.json` and `run-qwen4-35b-a3b-q8-par3.bat` (new; the
fallback `...-q4-split-par3` pair), both GPUs, Strata on :8411
**After:** none
**Seam:** `start-strata.ps1 -Model <size>`, the engine start log, `GET http://127.0.0.1:8411/slots`

- [x] `qwen4-35b-a3b-q8-par3`: copies of `strata-qwen4-35b-a3b-custom-ud-q8-k-xl.json` and its `run-*.bat`. Rename
      the size in the bat's `title` and `--config` path and in the JSON's `"log"`; set `"display_name"` to
      `UD-Q8_K_XL, 3 slots`; leave `args_written` (setup's record), packs, `before_load`, `idle_unload_s` and every
      other key as copied. Add `"--parallel", "3"` to `args` (the form `setup.py` writes, line ~967) and set
      `--max-context` so each slot holds 262,144. Strata's docs disagree on whether `--max-context` is per slot or
      the total (QWEN4_35B.md §6 against §7); start with 262144, and if `/slots` shows `n_ctx` 87,381 per slot, change
      it to 786432 and redo the VRAM box. `--kv-resident 32768` (the VRAM window, per slot), `--spec`, `--prefill`
      and the VRAM reserves stay as copied; a `LOW` line is fixed only by the reserve value the log asks for.
      **Ruling:** the `model-catalog.json` row for `qwen4-35b-a3b-q8-par3` lands in C1, not C3: once the config pair
      exists, `test-model-finder.ps1`'s real-launch-files check fails without a row. The row has no `speed` until C2
      measures one. If C2 drops the size, delete the row with the config.
- [ ] Started with `start-strata.ps1 -Model qwen4-35b-a3b-q8-par3`; `GET /slots` lists 3 slots, each `n_ctx` ≥ 262,144.
- [ ] Start log: all 10,240 experts in VRAM, no `LOW` line, no `page-locking refused`. Record VRAM free per card and
      free RAM after load, memory saver off (pass: ≥ 8 GB free).
- [ ] If Q8 fails any box above: build `qwen4-35b-a3b-q4-split-par3` from `strata-qwen4-35b-a3b-ud-q4_k_xl.json`
      with `"gpu": [0, 1]`, `"layer_split": "auto"` and the picture reader on the GPU (`"vision"."gpu": true`) as in
      the Q8 config, same three checks. If Q8 passes, strike this box as not needed and leave the Q4 split unbuilt.
- [ ] If both fail at 3 slots: the same checks at `"parallel": 2` on Q8, and say so in the Status line.
- [ ] Tool calls on the chosen size: `.\test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411` 3/3.
- [ ] `stop-strata.ps1` frees both cards.

Cancel if no build holds 2 slots of 262,144 with every expert in VRAM: record the numbers in README and archive.

### C2 — Concurrency bench and the keep-or-drop numbers · Opus 5.5 / high {#c2}

**Status:** not started. No script here sends parallel requests; `bench-depth.ps1` runs one at a time.
**Touches:** `bench-concurrent.py` (new), `logs\bench-concurrent-*`, README.md, Strata on :8411
**After:** C1
**Seam:** `python bench-concurrent.py <base url> <model id> --streams 1,2,3`

- [ ] `bench-concurrent.py`: standard library only (`urllib`, `threading`), streams `/v1/chat/completions` with
      thinking off, `max_tokens` 512 and `ignore_eos` true (as `bench-depth.ps1`). Prompts: `bench-depth.ps1`'s
      seeded pseudo-prose generator ported to Python, ~2k tokens plus its code task, a different seed per stream so
      no stream reuses another's prompt cache. Time to first token = first SSE chunk with content; decode tok/s =
      tokens after it over the time after it. Per run it records each stream and the total. `--reader` adds a
      ~50k-token request that starts 5 s after the writers and records the writers' slowest tok/s over 1 s windows
      while it reads. Writes `logs\bench-concurrent-<stamp>.jsonl` (one line per stream per run) and a `.txt` with,
      per arm and stream count, the median across rounds of the per-stream median and of the total.
- [ ] Arms on the C1 size, 3 interleaved rounds each with a warm-up before each (AGENTS.md § Working in this repo):
      default; `--batch-mtp --batch-groups 1` (BATCHING.md: drafts in batch slots on a two-stage split);
      `STRATA_PIPED_CONCURRENT=1` in `"env"` (QWEN4_35B.md: reading a prompt while slots decode). An arm is a config
      edit plus `stop-strata.ps1` / `start-strata.ps1`; Paul's one go covers the whole C2 session's restarts. The
      best arm is the highest per-stream median at 3 streams, ties (within 3%) broken by the reader floor.
- [ ] **Solo box:** one stream on the new size within 5% of the solo size's 2k code number (179 tok/s for Q8,
      README § Qwen4-35B-A3B on Strata). If it is slower, the extra slots took expert cache; record the gap.
- [ ] **Reader box:** the writers' floor during the 50k read, per arm.
- [ ] Best arm's flags in the config; README section "Qwen4 with three slots" with the table, the date, both GPUs
      undervolted, and the arms.
- [ ] Paul's keep-or-drop call in the Status line. Recommendation to give him: keep if 3 streams each hold ≥ 60
      tok/s and the writers' floor during the read is ≥ 10 tok/s.

Cancel (archive the plan, delete the C1 config) if Paul drops it.

### C3 — The new size in the tray, the catalog and every client · Sonnet 5.5 / medium {#c3}

**Status:** not started. Follows the Qwen4 install (`dev-notes/archive/qwen4-35b-a3b_SHIPPED.md`, client and catalog
boxes) and PR #50's `strata/<size>` names for sizes sharing an id.
**Touches:** `tray/LlamaTray.cs` (`StrataSizes`), `model-catalog.json`, `~\.pi\agent\models.json`,
`%APPDATA%\Code\User\chatLanguageModels.json`, `sync-opencode.ps1` output, README.md, AGENTS.md
**After:** C2 (only if Paul keeps it)
**Seam:** `.\test-model-finder.ps1`, `.\test-switchboard.ps1`, the tray menu

- [ ] `StrataSizes` gets `new StrataSize("qwen4-35b-a3b-q8-par3", "Qwen4 35B-A3B UD-Q8_K_XL, 3 conversations at
      262K", null)` after the two Qwen4 rows (the label names the build C1 chose); `install-tray.ps1` rerun, and the
      reply says the tray restarted.
- [ ] `model-catalog.json` row; `.\test-model-finder.ps1` passes.
- [ ] Red test first in `tray\tests` (run by `.\test-switchboard.ps1`): a third Strata size sharing
      `qwen4-35b-a3b-ud-q4_k_xl` gets its own `strata/<size>` name. If it passes before any change, PR #50's
      `SwitchTarget.Add` already covers it: say so and change no code. GPU 0 reservation needs nothing new:
      `Test-StrataGpu1` already refuses a two-GPU config.
- [ ] `.\test-switchboard.ps1` passes, and the front door lists `strata/qwen4-35b-a3b-q8-par3`.
- [ ] **Parallel through the front door:** 3 streams of `bench-concurrent.py` against `http://127.0.0.1:8409` with
      the token run concurrently (per-stream first tokens within the C2 timings, not one after another).
- [ ] Pi, VS Code and opencode (`sync-opencode.ps1`, restart opencode) list the size under the `strata` provider;
      the entry's display name says "3 slots".
- [ ] OpenCode background compaction on for this size only (Paul asked 2026-12-08; it is off globally because on a
      one-slot model the summary request blocks the live turn). OpenCode 2.4.5 has no per-model switch. From its code,
      untested: it skips the background summary when the last reply is older than the model's `settings.cache.ttl`
      minus 30 s, so `"ttl": "1s"` turns it off for one model. `sync-opencode.ps1` sets that on every other model
      entry and `compaction.background: false` leaves `opencode.jsonc`. Only the front door's `strata/<size>` entry can
      differ from the other Qwen4 sizes (the direct `strata` provider has one shared id). Check in the server log, past
      ~163k of context, that a one-slot model gets no second request and this size does. With all 3 slots busy the
      summary waits for a slot.
- [ ] AGENTS.md § Strata sizes list and README updated.
