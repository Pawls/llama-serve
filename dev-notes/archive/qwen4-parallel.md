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
> **Closed 2026-12-10:** every slice shipped; `qwen4-35b-a3b-q8-par3` is the kept size.
>
> **Branch:** `feat/qwen4-parallel`

- ~~[C1 — A Qwen4 size with 3 slots that keeps every expert in VRAM](#c1)~~
- ~~[C2 — Concurrency bench and the keep-or-drop numbers](#c2)~~
- ~~[C3 — The new size in the tray, the catalog and every client](#c3)~~
- ~~[C4 — Q8 with several conversations: what fits with every expert in VRAM](#c4)~~

## Traps

- **No session may start Strata unprompted** (AGENTS.md § Strata). C1 and C2 load models: each run needs Paul's go
  and idle GPUs (`nvidia-smi` first).
- Every Qwen4 config must keep the model id `qwen4-35b-a3b-ud-q4_k_xl`: Strata 0.2.27 turns pictures and the draft
  layer off for a Qwen4 id it does not know (README § Qwen4-35B-A3B on Strata).
- Paul never takes a context below 262,144 (memory `min-context-262k`): if 3 slots do not fit, the fallback is 2
  slots, never smaller slots.

### ~~C1 — A Qwen4 size with 3 slots that keeps every expert in VRAM~~ · Opus 5.5 / medium — SHIPPED 2026-12-10 {#c1}

**Status:** done 2026-12-10, engine 0.1.76. **The chosen size is `qwen4-35b-a3b-q4-split-par3`** (UD-Q4_K_XL on
both GPUs, `"layer_split": "20"`, `--batch 3`): 3 slots of 262,144, all 10,240 experts in VRAM, 8,620 / 5,742 MiB VRAM
free (GPU 0 / GPU 1), 22.8 GB RAM free, tool calls 3/3. Q8 with 3 slots holds 9,570 of 10,240 experts in VRAM (93%):
the slot sessions take 1.26 GiB per card from the expert cache; 1,514 / 1,840 MiB VRAM free, 27.6 GB RAM free. Its
config stays on disk for the C2 side arm below.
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
      **Note (from C1):** the 0.1.76 engine has no `--parallel` (exit with `unknown argument: --parallel`); its
      spelling is `--batch N` (or `--slots N`, BATCHING.md's table), and both configs carry `"--batch", "3"`.
      `--max-context` is per slot: 262144 gives `n_ctx` 262,144 on each. `start-strata.ps1` rewrites the config
      through `ConvertTo-Json` (4-space indent, LF) when it writes `idle_unload_s`, so a script editing these files
      must not assume setup's 1-space CRLF form.
- [x] Started with `start-strata.ps1 -Model qwen4-35b-a3b-q8-par3`; `GET /slots` lists 3 slots, each `n_ctx` ≥ 262,144.
- [x] Start log: all 10,240 experts in VRAM, no `LOW` line, no `page-locking refused`. Record VRAM free per card and
      free RAM after load, memory saver off (pass: ≥ 8 GB free).
- [x] If Q8 fails any box above: build `qwen4-35b-a3b-q4-split-par3` from `strata-qwen4-35b-a3b-ud-q4_k_xl.json`
      with `"gpu": [0, 1]`, `"layer_split": "auto"` and the picture reader on the GPU (`"vision"."gpu": true`) as in
      the Q8 config, same three checks. If Q8 passes, strike this box as not needed and leave the Q4 split unbuilt.
      **Ruling:** `"layer_split": "20"`, not `"auto"`. Auto chose layers 0-7 on GPU 0 (it probed GPU 0's link at
      6.6 GB/s), left GPU 0 16 GB free and GPU 1 short, and kept 90% of the experts in VRAM; 20/20 keeps 100%.
      **Ruling:** the VRAM reserves are the Q8 config's (`--vram-reserve-mib 1344`, `--vram-reserve-later-mib 1728`),
      not the single-card Q4's 512: GPU 0 drives the desktop (AGENTS.md § Strata).
- [x] ~~If both fail at 3 slots: the same checks at `"parallel": 2` on Q8, and say so in the Status line.~~ Not
      needed: the Q4 split passes at 3.
- [x] Tool calls on the chosen size: `.\test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411` 3/3.
- [x] `stop-strata.ps1` frees both cards.

Cancel if no build holds 2 slots of 262,144 with every expert in VRAM: record the numbers in README and archive.

### ~~C2 — Concurrency bench and the keep-or-drop numbers~~ · Opus 5.5 / high — SHIPPED 2026-12-10 {#c2}

**Status:** done 2026-12-10 (README § Qwen4 with three slots). **Paul kept the Q4 split** (2026-12-10). Kept arm:
`STRATA_BATCH_MTP=1` + `--batch-groups 1`, 85 tok/s per stream at 3 streams (259 total), 228 alone.
**Touches:** `bench-concurrent.py` (new), `logs\bench-concurrent-*`, README.md, Strata on :8411
**After:** C1
**Seam:** `python bench-concurrent.py <base url> <model id> --streams 1,2,3`

- [x] `bench-concurrent.py`: standard library only (`urllib`, `threading`), streams `/v1/chat/completions` with
      thinking off, `max_tokens` 512 and `ignore_eos` true (as `bench-depth.ps1`). Prompts: `bench-depth.ps1`'s
      seeded pseudo-prose generator ported to Python, ~2k tokens plus its code task, a different seed per stream so
      no stream reuses another's prompt cache. Time to first token = first SSE chunk with content; decode tok/s =
      tokens after it over the time after it. Per run it records each stream and the total. `--reader` adds a
      ~50k-token request that starts 5 s after the writers and records the writers' slowest tok/s over 1 s windows
      while it reads. Writes `logs\bench-concurrent-<stamp>.jsonl` (one line per stream per run) and a `.txt` with,
      per arm and stream count, the median across rounds of the per-stream median and of the total.
      **Ruling:** with `--reader` the writers ask for 4,096 tokens (`--reader-writer-tokens`), not 512: at ~60 tok/s
      512 tokens end before a 50k read does, and the floor would be measured over nothing.
      **Ruling:** arms interleave across restarts by running each arm with `--rounds 1 --arm <name> --jsonl <one
      file>`; the `.txt` summarizes the whole file per arm. Prompts are seeded from the clock, so no round reuses a
      slot's cached prompt.
      **Note (from C2):** checked against a fake server (40 tok/s per stream in 2-token chunks, a 3 s read at 10
      tok/s): the script reported 40.2 / 120.4 tok/s at 1 / 3 streams, a 3.02 s read and a 10.0 tok/s floor. Usage:
      `python bench-concurrent.py http://127.0.0.1:8411 qwen4-35b-a3b-ud-q4_k_xl --arm default --rounds 1 --jsonl
      logs\bench-concurrent-c2.jsonl`, then the same with `--reader --streams 2`.
- [x] Arms on the C1 size, 3 interleaved rounds each with a warm-up before each (AGENTS.md § Working in this repo):
      default; `--batch-mtp --batch-groups 1` (BATCHING.md: drafts in batch slots on a two-stage split);
      `STRATA_PIPED_CONCURRENT=1` in `"env"` (QWEN4_35B.md: reading a prompt while slots decode). An arm is a config
      edit plus `stop-strata.ps1` / `start-strata.ps1`; Paul's one go covers the whole C2 session's restarts. The
      best arm is the highest per-stream median at 3 streams, ties (within 3%) broken by the reader floor.
      **Note (from C2):** Strata's launcher drops `--batch-mtp` from a Qwen4 config's `args` (`qwen4_kind.py`
      `_without(..., "--batch-mtp")`), so the first round of that arm ran without it; it was rerun with
      `"env": {"STRATA_BATCH_MTP": "1"}`, which the engine log confirms (`3 slot drafters on CUDA1`).
      `STRATA_PIPED_CONCURRENT=1` is refused by the engine beside a GGUF read in place (both Qwen4 builds), so that
      arm equals default; it would need an `experts.bin` RAM arena, which setup does not build for Qwen4.
- [x] **Solo box:** one stream on the new size within 5% of the solo size's 2k code number (README § Qwen4-35B-A3B
      on Strata: the Q4 size on GPU 1 alone; the catalog has 200 tok/s). If it is slower, record the gap.
      Result: `bench-depth.ps1 -Depth 2000` code 223 / essay 179 against 200 / 160: 11-12% faster, not slower.
- [x] **Q8 side arm:** the default arm once on `qwen4-35b-a3b-q8-par3` (93% of experts in VRAM), 1 and 3 streams.
      If its per-stream median at 3 streams is within 10% of the Q4 split's, offer Paul Q8 as the kept size (more
      accurate). Delete the size not kept (config pair and `model-catalog.json` row) at the end of C2.
      Result: 178 alone (the solo Q8 size's speed), 60 per stream at 3 (23% under the Q4 split): not offered.
      **Ruling:** the Q8 config stays on disk for C4 (Paul's ask) instead of being deleted here.
- [x] **Reader box:** the writers' floor during the 50k read, per arm.
      Result: 0 tok/s on every arm, which says less than it looks: the slots decode between the prompt's 4,096-token
      chunks, so a 1 s window inside a chunk is empty. `bench-concurrent.py` now also records the writers' mean tok/s
      during the read and their longest pause: 43.5 tok/s and 1.1 s on the kept arm, read 18.0 s.
      `STRATA_BATCH_DECODE_SHARE=2.0` (an extra arm, 3 rounds): 88 tok/s, 1.1 s, but the read takes 35.4 s.
      **Ruling:** the decode share stays at its default 0.5; doubling every long read costs the reading conversation
      more than the writers gain.
- [x] Best arm's flags in the config; README section "Qwen4 with three slots" with the table, the date, both GPUs
      undervolted, and the arms.
- [x] Paul's keep-or-drop call in the Status line. Recommendation to give him: keep if 3 streams each hold ≥ 60
      tok/s and the writers' floor during the read is ≥ 10 tok/s.
      Recommendation given 2026-12-10: keep. 85 tok/s per stream passes; the 1 s floor misses, but the writers'
      longest pause during a 50k read is 1.1 s and they average 43.5 tok/s through it.
      Result: Paul chose keep, 2026-12-10. C4 may still replace it with a Q8 size.

Cancel (archive the plan, delete the C1 config) if Paul drops it.

### ~~C3 — The new size in the tray, the catalog and every client~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-10 {#c3}

**Status:** done 2026-12-10. Follows the Qwen4 install (`dev-notes/archive/qwen4-35b-a3b_SHIPPED.md`, client and catalog
boxes) and PR #50's `strata/<size>` names for sizes sharing an id.
**Touches:** `tray/LlamaTray.cs` (`StrataSizes`), `model-catalog.json`, `~\.pi\agent\models.json`,
`%APPDATA%\Code\User\chatLanguageModels.json`, `sync-opencode.ps1` output, README.md, AGENTS.md
**After:** C4 (it wires the size Paul picks there; only if he keeps one)
**Seam:** `.\test-model-finder.ps1`, `.\test-switchboard.ps1`, the tray menu

- [x] `StrataSizes` gets `new StrataSize("qwen4-35b-a3b-q8-par3", "Qwen4 35B-A3B UD-Q8_K_XL, 3 conversations at
      262K", null)` after the two Qwen4 rows (the label names the build C4 picked); `install-tray.ps1` rerun, and the
      reply says the tray restarted.
      Note: the constructor takes four arguments; the row is name "Qwen4 35B-A3B UD-Q8_K_XL, 3 slots", detail "3
      conversations at 262K, images".
- [x] `model-catalog.json` row (C1 added it without `speed`): add C4's speeds (`q8x3-gpuvis1`); `.\test-model-finder.ps1` passes.
      **Ruling:** no `speed`: the other rows are `bench-depth.ps1` net tok/s, and this size has only
      `bench-concurrent.py` figures (187 alone, 62 per stream at 3), which are in the description instead.
- [x] Red test first in `tray\tests` (run by `.\test-switchboard.ps1`): a third Strata size sharing
      `qwen4-35b-a3b-ud-q4_k_xl` gets its own `strata/<size>` name. If it passes before any change, PR #50's
      `SwitchTarget.Add` already covers it: say so and change no code. GPU 0 reservation needs nothing new:
      `Test-StrataGpu1` already refuses a two-GPU config.
      Result: it passed before any change; the check stays as a pin and no switchboard code changed.
- [x] `.\test-switchboard.ps1` passes, and the front door lists `strata/qwen4-35b-a3b-q8-par3`.
- [x] **Parallel through the front door:** 3 streams of `bench-concurrent.py` against `http://127.0.0.1:8409` with
      the token run concurrently (per-stream first tokens within the C4 timings, not one after another).
      Result (Paul's go, task #107): first tokens at 1.1 / 2.3 / 3.4 s (C4: ~2.1), all three decoding at once, median
      57 tok/s per stream and 174 total against 62 / 189 direct; one round, no errors.
- [x] Pi, VS Code and opencode (`sync-opencode.ps1`, restart opencode) list the size under the `strata` provider;
      the entry's display name says "3 slots".
      **Ruling:** Pi, VS Code and the direct `strata` provider have one entry per model id, so there is no separate
      3-slot entry: Pi's and VS Code's shared entry is renamed "Qwen4 35B-A3B (Strata: 1M, or 3 slots of 262K)" and
      keeps 1M. opencode's `strata` entry takes the smallest context of the three, 262K. Only the front door's
      `strata/qwen4-35b-a3b-q8-par3` names the size alone. opencode still needs a restart to read the new file.
- [x] OpenCode background compaction on for this size only (Paul asked 2026-12-08; it is off globally because on a
      one-slot model the summary request blocks the live turn). OpenCode 2.4.5 has no per-model switch. From its code,
      untested: it skips the background summary when the last reply is older than the model's `settings.cache.ttl`
      minus 30 s, so `"ttl": "1s"` turns it off for one model. `sync-opencode.ps1` sets that on every other model
      entry and `compaction.background: false` leaves `opencode.jsonc`. Only the front door's `strata/<size>` entry can
      differ from the other Qwen4 sizes (the direct `strata` provider has one shared id). Check in the server log, past
      ~163k of context, that a one-slot model gets no second request and this size does. With all 3 slots busy the
      summary waits for a slot.
      **Note:** config written and tested (`sync-opencode.tests.ps1` § slots): `Get-StrataConfigs` now reports
      `Slots` from `--batch`, and only multi-slot entries go without the ttl.
      Result: two-turn sessions to ~180k tokens on the loaded 3-slot size. Its own front-door entry sent a summary
      request while the second prompt was still being read, and another after the reply. The direct `strata` entry
      (ttl 1s, same server) sent the reply request alone.
      **Ruling (Paul, task #108: keep 1M):** the shared entries keep 1M in Pi, VS Code and, from this slice's last
      commit, opencode (`sync-opencode.ps1` takes the largest context of the sizes sharing an id; it took the
      smallest). Past 262K on the 3-slot size Strata answers 400; Pi 1.6.0 and opencode 2.4.5 each compacted and
      resent by themselves, tried with two ~170k-token attachments. VS Code not tried.
- [x] AGENTS.md § Strata sizes list and README updated.

### ~~C4 — Q8 with several conversations: what fits with every expert in VRAM~~ · Opus 5.5 / medium — SHIPPED 2026-12-10 {#c4}

**Status:** done 2026-12-10 (README § Q8 with every expert in VRAM). **Paul picked `qwen4-35b-a3b-q8-par3`.** Q8 at 3 × 262,144
holds all 10,240 experts only with the picture reader on the CPU; with it on GPU 1 (the config now) 9,851 and 62 tok/s
per stream at 3, against the Q4 split's 85.
Paul asked 2026-12-10: some users report Qwen4 answering inconsistently at Q4, so he wants
to see what Q8 can do with more than one conversation. **He accepts a slightly smaller context per slot for Q8, or 2
slots at a larger context** (an exception to the 262K floor for this size only). C1 measured Q8 at 3 × 262,144: 9,570
of 10,240 experts in VRAM, the slot sessions taking 1.26 GiB per card from the expert cache.
**Touches:** `F:\AI\strata\terminal\strata-qwen4-35b-a3b-q8-par3.json` (and a `-par2` pair if built), Strata on :8411
**After:** C2 (its Q8 side arm says what 93% costs in speed)
**Seam:** the start log's `token graph hit path: N resident experts`, `GET /slots`, `bench-concurrent.py`

- [x] Q8 at 2 slots: find the largest `--max-context` (262,144 or more) that keeps 10,240 experts in VRAM, with
      no `LOW` line and ≥ 8 GB free RAM.
      Result: 262,144 holds 10,240 (29.4 GB RAM free); 393,216 holds 10,202 at `--vram-reserve-later-mib 640`,
      524,288 holds 10,094. All need the four changes in the next box.
- [x] Q8 at 3 slots: find the largest context per slot below 262,144 that keeps 10,240 in VRAM; also try a smaller
      `--kv-resident` (the VRAM window per slot) at 262,144 before shrinking the context.
      Result: **3 × 262,144 holds all 10,240** with no `LOW` line, 2,066 / 752 MiB VRAM free (GPU 0 / GPU 1), 26.8
      GB RAM free, no context cut. It takes four changes to C1's Q8 config, each probed one at a time (one start
      each, 2026-12-10; the full table is in README § Q8 with every expert in VRAM):
      `--kv-resident 20480` (the minimum; 0.36 GiB per slot session instead of 0.42), the picture reader on the
      CPU (`"vision"."gpu": false`: strata-vision takes 1,014 MiB on GPU 1), `--vram-reserve-later-mib 400` (it is
      GPU 1's reserve in a split; at 1728 it held the room the picture reader used), and `"layer_split": "20"`
      (with GPU 1 freed, auto moved a layer to it and left GPU 0 256 experts short).
      **Note (from C4):** a shorter context is not the lever it looked like. The K/V streams from RAM, but each slot
      session's VRAM grows with `--max-context` (0.31 / 0.42 / 0.64 GiB per card at 128K / 256K / 512K), so 128K
      slots won only 288 experts back (9,858). The solo Q8 1M size also held only 9,963 on its last start (GPU 0's
      desktop share varies), so "all 10,240" is never guaranteed on GPU 0.
- [x] `bench-concurrent.py` default arm on each candidate (1/2/3 streams and the reader), against C2's Q4 split.
      Result (README § Q8 with every expert in VRAM): per stream at 3, Q8 66 (70 with `STRATA_BATCH_MTP=1`)
      against the Q4 split's 85; alone 202 against 228; writers during a 50k read 22.2 against 43.5 tok/s. Q8 at 2
      slots of 393,216: 106 each at 2 streams, but one writer beside a 50k read gets 1.2 tok/s with an 8.7 s pause.
      **Ruling:** both drafter arms were measured; the config carries the default arm, the one that keeps all
      10,240 (batch MTP holds 10,224, 7% faster at 3 streams, 7% slower alone). `qwen4-35b-a3b-q8-par3` carries
      the four changes; no `-par2` pair was built, so Q8 at 2 is a config edit if Paul picks it.
      **Ruling (Paul, 2026-12-10: BoxelBuilder sends many screenshots):** the picture reader stays on the GPU,
      pinned with `"vision"."cuda_device": 1` and `--vram-reserve-later-mib 1728`: 9,851 experts (96%), 4.2 s a
      screenshot against ~40 s on the CPU, 62 tok/s per stream at 3 against 66. Unpinned, it started on GPU 0 once in
      four starts. The on-demand reader (`"elastic"`) cannot help: the engine turns `--vram-elastic` off on a split.
- [x] Paul picks Q4 split, Q8 at 2, or Q8 at 3; the size not picked is deleted with its catalog row, and C3 wires the
      pick.
      Result: **Paul picked Q8 at 3 with the reader on GPU 1** (2026-12-10). The Q4 split's config pair, log and
      catalog row are deleted.
