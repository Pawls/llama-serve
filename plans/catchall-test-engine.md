# Plan: a catch-all test engine for unused models

> **Why:** 244.7 GB under `F:\AI\models\llm` (the catalog's unused list, regenerated 2026-12-07) is wired into no
> engine: the finder lists it with a Delete button and no way to try it. Paul wants to load each one once, chat with
> it, then keep it (promote to a preset) or delete it. The loads must stay finder-only: no client request may
> auto-load an untested model, and none of them may appear on :8410, where every client lists them.
>
> **Done means:** every unused `models\llm` row that holds a full-model GGUF gets a **Load** button in the finder's
> "Not used by llama-serve" list (utility, standalone-drafter and hub-blob rows stay Delete-only). Its Load
> (page → front door → tray) starts a throwaway loopback `llama-server` on :8413 with the router's safe flags at
> 16k context, and once it is up the front door proxies chat to it (:8413 also answers directly). Only the finder
> can start it — a chat request never loads one and a dead one is never restarted. Any real engine starting makes
> it yield. README and AGENTS name it.
>
> **Review focus:** a test-server process mistaken for the router after the `RouterRunning` narrowing (S3:
> discrimination box) · a chat request restarting a dead test server, breaking finder-only (S4: no-restart box) ·
> the forwarded body's model field wrong, so :8413 rejects the proxy (S4: rewrite box) · a big unused model spilling
> silently through WDDM (S2: spill box) · deleting a loaded test model's folder (S4: removal-guard box).
>
> **Next:** S1 — catch-all entries in the catalog + fixture tests
>
> **Branch:** not cut yet (`feat/catchall-test-engine`, one PR for the arc)

- [S1 — Catalog: which unused models are loadable](#s1)
- [S2 — start-test-server.ps1: the test engine](#s2)
- [S3 — Tray: test-engine state, exclusivity and loading](#s3)
- [S4 — Front door: load, proxy and the finder-only guards](#s4)
- [S5 — Finder: Load buttons on the unused list, and docs](#s5)

## Traps

- **Never start Strata or ninfer, or load a router model, to verify this** (AGENTS.md § Strata): the feature's own
  checks load only test models, and only after `nvidia-smi` shows both GPUs idle. Any box that would unload a loaded
  Strata model is skipped with a reason.
- The tray compiles with the .NET Framework `csc.exe` (C# 5: no string interpolation, no `?.`). `install-tray.ps1`
  restarts the user's tray; say so.
- `ServerProcesses.RouterRunning()` matches any `llama-server` under `F:\AI\llama.cpp\` with no command-line check,
  so a test server would read as the router. The S3 discriminator must keep counting router children as the router,
  and a running router must never read as the test server.
- WDDM spills VRAM into system RAM instead of failing: a card near 24,576 MiB used after a test load means a spill.
  The 16k context default exists to bound KV; do not raise it without measuring.
- `test-switchboard.ps1` compiles only `tray/Switchboard.cs`, `RequestLoop.cs`, `EngineClients.cs`, `ModelFinder.cs`
  and the tests. An `ISwitchHost` change must update `FakeHost` in `tray/tests/SwitchboardTests.cs` in the same
  commit, or the build fails.
- Hub hardlinks: a `hub\models--*` file and its publisher-folder file are one file. Dedupe catch-all candidates by
  file id (`Get-FileFacts`), or one file becomes two entries and deleting one side frees nothing.
- Never add presets for test models: a preset publishes the model on :8410, which every client lists. The test
  engine is a separate loopback-only process; `presets.ini` is never touched.

## Decisions

- (user) The catch-all covers everything chat-capable, roleplay and NSFW included; the Load button is the curation.
  Test, then promote the keepers or delete the rest.
- (user) Loaded test models are also served through the front door, so one token and base URL cover the testing;
  :8413 stays directly reachable for bench scripts and `test-tool-calls.ps1`.
- (agent's call) One catch-all entry per unused row, holding the row's largest full-model GGUF set (shard-aware).
  Per-quant entries would put two Load buttons on one row; the keep-or-delete verdict is per model, not per quant.
  A component file misnamed as a model (the 0.9 GB FastMTP file) can win a row it does not belong to —
  llama-server's failure surfaces in the row, which is acceptable.
- (agent's call) The test server binds 127.0.0.1 only and never follows ShareOnNetwork. Default context 16k;
  deeper-context testing belongs in a real preset.
- (agent's call) GPU 0 reserved → the test load is refused, like a two-GPU router preset. GPU-1-only test loads
  can come later.
- (agent's call) Stopping the test server is a process kill: llama-server has no graceful shutdown and holds
  nothing persistent.

## S1 — Catalog: which unused models are loadable · Sonnet 5.5 / medium {#s1}

**Status:** not started.
**Touches:** `model-catalog.ps1`, `tray/tests/model-catalog.tests.ps1`
**After:** none
**Seam:** the catalog JSON `model-catalog.ps1` writes (its new `catchall` array), via the fixtures in
`tray/tests/model-catalog.tests.ps1`.

The unused scan already walks every row; this adds a second pass that decides, per row under `F:\AI\models\llm`,
whether a `llama-server` could load it. Rules, all decided:

- A row qualifies when its path is under `$ModelsDir` and it is not a hub blob file row (a path matching
  `models--[^\\]+\\blobs\\` — hash names carry no identity; their real identity lives in the publisher folder).
- Candidates: the row's `.gguf` files that are not drafter-named (name starts with `mtp-` or contains `dflash`,
  case-insensitive), not utility-named (path matches `(?i)embed|bge|asr|whisper|rerank`), and not mmproj (name
  matches `^mmproj-`). The utility rule is why nomic-embed, bge-small and Qwen3-ASR stay Delete-only.
- Sets: group candidates into shard sets (`-00001-of-0000N`, the `Expand-Shards` pattern) or singles; a set's
  bytes are its deduped-by-file-id total. Pick the largest set (ties: first in row order). Its shard 1 (or the
  single file) is the entry's `path`.
- Duplicate rule: process rows in list order (publisher rows come first). The chosen set claims its file ids; a
  later row whose largest candidate set has any claimed id is skipped. This is what keeps the hub duplicates
  (grug, Qwen3.5-4B) out.
- mmproj: for a folder row, attach it when exactly one `^mmproj-.*\.gguf$` file exists in the row and is not part
  of the chosen set; several → attach none.
- Entry shape: `{ id, row, path, mmproj, bytes, gpus: "both" }`. `id` is the row path relative to `$ModelsDir`,
  lowercased, runs of non-`[a-z0-9]` become `-`, trimmed; on collision append `-2`, `-3`, ... (deterministic in
  row order). `bytes` is the chosen set's total.

- [ ] Red fixtures first, in the `model-catalog.tests.ps1` fixture pattern: a folder with one GGUF + one mmproj
      (entry carries the mmproj); a folder with two quants + one drafter + one mmproj (one entry, the larger
      quant, mmproj attached); a shard set (path is shard 1, bytes are the set total); a hub folder duplicating
      the first (no entry); utility rows named embed/bge/asr (none); drafter single-file rows `^mtp-…` and
      `…DFlash…` (none); a hub blob file row (none); a partly-used publisher folder with one unused GGUF (entry);
      an id collision (counter suffix); a Strata-data or ninfer unused row (none — catch-all is `models\llm`
      only).
- [ ] Detection runs as a second pass over the collected `$unused` rows under `$ModelsDir`, reusing
      `Get-FileFacts`; the existing output (`entries`, `unused`, `unusedBytes`, `caches`, `missing`, `families`,
      `benchmarks`) is unchanged.
- [ ] Real-tree check: `.\model-catalog.ps1`, then in `logs\model-catalog.json` — grug appears once (publisher
      row), the hub grug row has no entry; the HauhauCS Qwen3.8-Aggressive folder's entry `path` is the Q4_K_P
      file; the incoai DFlash2-Q8 and `mtp-gemma-4-26B` rows have none; nomic/bge/ASR have none; the Q3_K_XL and
      Fable Q4_K_M rows do; expect roughly 17-20 entries.
- [ ] `.\test-model-finder.ps1` passes; no existing test regresses.

Strike when the real tree yields one entry per loadable unused row and every fixture passes.

## S2 — start-test-server.ps1: the test engine · Sonnet 5.5 / medium {#s2}

**Status:** not started.
**Touches:** `start-test-server.ps1` (new)
**After:** none
**Seam:** `start-test-server.ps1 -Model <gguf> [-Mmproj <file>] [-Port 8413] [-Context 16384]` → an OpenAI
endpoint on the port.

Style per AGENTS.md § Working in this repo: header comment with usage and what it needs, `$ErrorActionPreference =
'Stop'`, paths from `$PSScriptRoot`. `$Build = 'b10951'` with a comment to keep it in step with `start-router.ps1`
(the llama.cpp upgrade note lands in S5).

Flags, exactly (mirroring `presets.ini` `[*]` and `[qwen3.8-27b]`, minus the per-model samplers):

- `--model <path>`, `--mmproj <path>` when given, `--host 127.0.0.1`, `--port <Port>`, `--jinja`,
  `--flash-attn on`, `-ngl 999`, `--cache-type-k q8_0 --cache-type-v q8_0`, `--ctx-size <Context>` (default
  16384), `--batch-size 2048`, `--ubatch-size 512`, `--parallel 1`, `--tensor-split 0.45,0.55`.
- `$env:CUDA_DEVICE_ORDER = 'PCI_BUS_ID'` before launch (the router's two-identical-cards rule).
- `--sleep-idle-seconds`: check `llama-server --help` for the flag on b10951 first. If it exists, pass
  `$IdleSeconds = (Get-TraySetting 'RouterIdleMinutes') * 60` when > 0 (same source as the router's); if not,
  omit and say so in the header comment (the server then stays loaded until stopped).
- Stop `ninfer` first via `stop-ninfer.ps1` (as `start-router.ps1` does; confirm it no-ops when ninfer is stopped).
- Refuse while `ReserveGpu0` (`tray-settings.ps1`'s `Get-TraySetting`), with the tray's refusal wording pattern.
- Log via `cmd /c "... 2>&1" | Tee-Object` to `logs\test-server.log`, rotating the old one to `.prev` (the
  `server.log` pattern).
- Write `logs\test-server.json` `{ model, mmproj, port, started }` after launch, so the tray and a manual run have
  a record (no pid: the tray finds the process by command line).
- Validate `-Model` exists up front and throw with a clear message; same for `-Mmproj` when given.

- [ ] The script exists in the repo style; `pwsh -NoProfile -File start-test-server.ps1 -Model <missing>` throws
      the clear message.
- [ ] `--sleep-idle-seconds` present or absent on b10951 is recorded in the header comment (and in the S5 README
      text if absent).
- [ ] Manual, GPUs idle (`nvidia-smi` first): pick the smallest chat-capable entry from the S1 catch-all list
      (prefer a Qwen3.8-family file, whose template is known). Run the script; `curl http://127.0.0.1:8413/health`
      → ok. One chat completion (`max_tokens` 32) → text back.
- [ ] Spill box: after the load, `nvidia-smi` shows neither card near 24,576 MiB. If a card is near it, record the
      model and stop — do not raise the context; a spill at 16k on a model this size is a finding for the plan.
- [ ] `Select-String -Path logs\test-server.log -Pattern 'retrying without pipeline'` → no hit (the degraded-load
      check, AGENTS.md § Verifying changes).
- [ ] Stop: the process exits and VRAM frees (`nvidia-smi`).
- [ ] ReserveGpu0 refusal: temporarily set `ReserveGpu0` in `tray-settings.json` (restore after; the tray only
      writes it on a toggle, so a running tray is not disturbed), run the script, expect the refusal.
- [ ] `.\test-switchboard.ps1` and `.\test-model-finder.ps1` still pass (nothing they compile changed).

Strike when one real unused model loads, answers a chat completion and stops cleanly.

## S3 — Tray: test-engine state, exclusivity and loading · Opus 5.5 / high {#s3}

**Status:** not started.
**Note (from S2):** the script writes `logs\test-server.json` (model, mmproj, port, started; no pid) and tees to
`logs\test-server.log` (`.prev` on rotation). The tray finds the process by command line, not by pid.
**Touches:** `tray/LlamaTray.cs`, `tray/TraySwitchboard.cs`
**After:** S1, S2
**Seam:** the tray's state — `EngineStatus()`'s new `test` section, visible at the finder's `/status.json` — and
`/switchboard/free` (front door on, Paul's token).

The tray gains a fourth engine: a test server on :8413 that it can start, watch, stop and yield to.

Design, all decided:

- One WMI query per `RefreshAsync` lists `llama-server` processes (pid + command line), the way
  `StrataServerScript` already queries WMI. `TestServerRunning()` = a `llama-server` whose exe is under
  `F:\AI\llama.cpp\` and whose command line contains `--port 8413`. `RouterRunning()` = exe under
  `F:\AI\llama.cpp\` **without** `--port 8413` (children still count). The 8413 health probe is gated on
  `TestServerRunning()` exactly like ninfer's probe is gated on its process (a connect to a closed port takes
  ~2 s).
- `TestState { Stopped, Starting, Ready }` field, classified each poll: process + health ok → `Ready`; process
  alive, no health → `Starting`; neither → `Stopped`. `logs\test-server.json` gives the display path; a stale
  file with no process reads `Stopped`.
- `StopTestServerAsync(reason)`: WMI pid → kill → wait for exit → one `Notify` toast. Also removes the test
  `SwitchTarget` from `switchTargets`.
- `EnsureTestAsync(catalogId)`: read `logs\model-catalog.json`'s `catchall` fresh on every call
  (`JavaScriptSerializer`, the `NoRefusals.Load` pattern); unknown id → error naming the id; `reserveGpu0` →
  refuse (the `EnsureRouterAsync` wording pattern). Extract the free-the-GPUs body of `ISwitchHost.FreeAsync`
  into a private `FreeGpusAsync(reason)` (stop ninfer, unload Strata, unload the router's active model, stop the
  test server) — `FreeAsync` and `EnsureTestAsync` both call it. Then start `start-test-server.ps1` through the
  tray's existing script-start helper with quoted `-Model`/`-Mmproj` paths; wait for health (the `StatusQuery`
  pattern, ≤ 6 min like `SwitchRouterWait`); the wait aborts early with an error when the process dies without
  health, reading the tail of `logs\test-server.log` for the message. On ready: read `/v1/models`'s `data[0].id`
  as the reported id, add the test `SwitchTarget` (`engine: "test"`, `modelId = catalog id`,
  `baseUrl http://127.0.0.1:8413`, `upstreamId = reported id`, `entryId = catalog id`), `Notify` on success.
  S4 is its first caller; the boxes below verify the paths reachable without that endpoint.
- `EngineStatus()` gains `"test": { state, id, model, reportedId }`.
- `ISwitchHost.FreeAsync` stops the test server (through `FreeGpusAsync`).
- `EnsureRouterAsync` / `EnsureStrataAsync` / `EnsureNinferAsync` each stop the test server first (per-engine
  reason wording).
- Poll rule: when `testState == Ready` and another engine holds the GPUs (Strata loaded, router Loading/Loaded,
  ninfer not stopped) and the conflict was not this poll's own `Ensure*` call, `StopTestServerAsync` + one toast
  per episode (a flag reset when `testState` returns to `Stopped`) — this catches manually launched Strata/router/
  ninfer within a poll.

- [ ] Discrimination box: with only the test server up, `/status.json` shows router `Stopped`; with the router up
      (and a model loaded), no process matches `--port 8413` → `test` `Stopped`. Both directions verified on the
      real tray after `install-tray.ps1`.
- [ ] Manual, GPUs idle: start the script by hand (the S2 model); `/status.json` shows `test` Ready with its
      path; `POST /switchboard/free` (front door on) stops it, `status.json` shows `Stopped`.
- [ ] Manual: with the test server up, start Strata from the tray menu (only when no Strata model is loaded —
      never unload a loaded one; skip with a reason if one is loaded) → the test server stops + toast. Same for
      starting the router / loading a router preset from the tray.
- [ ] No regression: `.\test-switchboard.ps1` and `.\test-model-finder.ps1` pass.
- [ ] `install-tray.ps1` runs; tell Paul the tray restarted.

Strike when the tray watches, stops and yields the test engine correctly (`EnsureTestAsync`'s end-to-end run is
proven by S4's real boxes).

## S4 — Front door: load, proxy and the finder-only guards · Sonnet 5.5 / high {#s4}

**Status:** not started.
**Note (from S3):** `EnsureTestAsync(catalogId)` exists and returns null once ready; `EngineStatus().test` carries
`{ state, id, model, reportedId }`; `switchTargets` gains/loses the test target as the server comes and goes.
**Touches:** `tray/Switchboard.cs`, `tray/TraySwitchboard.cs`, `tray/tests/SwitchboardTests.cs`
**After:** S1, S2, S3
**Seam:** the front door's HTTP surface (`POST /switchboard/load` with `engine: "test"`, the chat proxy, the 404
hint) through `tray/tests/SwitchboardTests.cs` with `FakeHost`/`FakeEngine`.

The front door learns the fourth engine: `/switchboard/load` accepts `engine: "test"`, a loaded test model is a
target like any other, and the finder-only rule is enforced at two points — a chat request never starts one, and
a dead one is never restarted.

- `ISwitchHost` gains `Task<string> LoadTestAsync(string id)` (null once ready, else why not) and
  `Task<string> TestHintAsync(string id)` (the hint when `id` is a known catch-all id, else null). `FakeHost`
  records both calls; defaults null.
- `Switchboard.LoadAsync`: `engine == "test"` routes to a background `RunTestLoadAsync(id)`: 202
  `{"state":"loading"}` at once, `loads["test/<id>"]` goes `ready`/`failed` with the error, a second load of the
  same id while one runs is a 202 no-op. An unknown id surfaces as `failed` (one path; the finder shows the
  error).
- Chat: a request naming a loaded test target goes through `PrepareAsync` → `EnsureAsync` as today.
  `TraySwitchboard.EnsureAsync`'s `switch (target.Engine)` gains `case "test"`: `testState == Ready &&
  reportedId == target.UpstreamId` → null, else the error "The test server for <id> is not running. Load it from
  the model finder (port 8407) first." — it never starts the server. `IsTargetReady` gains the same `case
  "test"`.
- `BodyFor` rewrites the request's `model` to `target.UpstreamId` (the reported id) for test targets; the test
  asserts the body the FakeEngine receives.
- 404 hint: `HandleAsync`'s model-not-found path consults `host.TestHintAsync(model)`; a non-null hint replaces
  the message (type stays `model_not_found`).
- `CurrentAsync` excludes the test engine: a model-less request while only the test server is up still answers
  400 "Name a model..." (unchanged).
- `BuildSwitchTargets` appends the current test target when `testState == Ready`, so a rebuild (after a removal)
  keeps it.
- Removal guard: `TraySwitchboard.DeletePathAsync` (kind `unused`): when the test server is up and its model path
  equals the requested path or lies under it → 409 busy "The test server is serving <path>. Stop it first (Free,
  or load another model)." A dry-run preview still answers.

- [ ] Red tests first (existing load-endpoint test pattern): load with `engine: "test"` → 202, `loads` keyed
      `test/<id>`, success → `ready`, failure → `failed` with the error, double load → 202 no-op.
- [ ] No-restart box: a chat request naming a test id whose server died → 503 with the "not running... load it
      from the model finder first" message, and `FakeHost`'s load counter unchanged (nothing started).
- [ ] Rewrite box: a chat request naming a loaded test target → the FakeEngine receives a body whose `model`
      equals the reported id.
- [ ] Hint box: naming a known catch-all id → 404 `model_not_found` whose message is the hint; naming an id with
      no hint → the existing message.
- [ ] Removal guard at the seam: the FakeHost's 409 passes through unchanged (existing pattern).
- [ ] Real, front door on (if off, ask Paul to tick **Front door**; GPUs idle): `POST /switchboard/load`
      `{"engine":"test","id":"<an S1 slug>"}` → 202 → `loads` ready; `/v1/models` lists the slug; one chat
      completion via :8409 (`model` = slug, `max_tokens` 32) → text; then kill the server process by hand → chat
      again → 503 "not running..." and no restart; `/switchboard/free` → gone.
- [ ] Removal guard, real: load a test model, then try to delete its unused row (real delete, not dry-run) →
      409; after Free, the delete works.
- [ ] `.\test-switchboard.ps1` passes with the new cases; `.\test-model-finder.ps1` passes.
- [ ] `install-tray.ps1` runs; tell Paul the tray restarted.

Strike when a test model loads through the front door, answers chat, refuses to restart itself and is protected
from deletion while loaded.

## S5 — Finder: Load buttons on the unused list, and docs · Sonnet 5.5 / medium {#s5}

**Status:** not started.
**Note (from S4):** `/switchboard/load` accepts `{"engine":"test","id":<slug>}`; `/switchboard/status`'s `loads`
keys are `test/<id>`; `EngineStatus().test` = `{ state, id, model, reportedId }`.
**Touches:** `web/model-finder.js`, `web/model-finder.html`, `web/model-finder.test.mjs`, `README.md`, `AGENTS.md`
**After:** S4
**Seam:** the page's exported rules (`web/model-finder.test.mjs`) and the unused-section rendering.

- The unused-section row builder (`diskRow`, web/model-finder.js ~line 541) adds a **Load** button to rows that
  have a catch-all entry (join `catalog.catchall` by the entry's `row` == the row's path). Status comes from the
  existing status/loads polling, keyed `test/<id>` (the `loadKey` pattern). While loading: the row shows the
  loading state; failed: the error in the row (existing patterns).
- `loadBlocker` rules for these rows: `front_door` null → disabled ("front door is off"); `front_door` `"local"`
  and the page is not on a loopback host → disabled; `reserve_gpu0` → disabled (every catch-all entry is
  `gpus: "both"`). One entry per row, so one button per row.
- The section summary line gains a sentence that loadable rows can be tested (Load), so the section is
  discoverable.
- Real: open the finder (8407), the ~18 loadable unused rows show **Load**, utility/drafter/hub-blob rows show
  Delete only. Click Load (front door on, GPUs idle): row shows loading → ready → chat through :8409 works
  (already proven in S4) → Free.
- README § Using the model finder: the "Files no model uses" paragraph gains the Load mention; a new short
  paragraph "Testing an unused model" covers: the test engine (:8413, loopback only, never shared), finder-only
  loads (front-door token), chat through :8409 or straight to :8413, the spill caveat (check `nvidia-smi`, a card
  near 24,576 MiB means spilling), promote-to-preset-or-delete, and that the list re-derives when the catalog
  rebuilds.
- AGENTS.md: the model-finder bullet gains the catch-all + Load; the exclusivity sentence covers the test server
  (yields like a guest; only the finder starts it); the ports list gains 8413; the llama.cpp upgrade note in
  § Working in this repo gains `start-test-server.ps1`'s `$Build`; § Plans in flight's line for this plan is
  updated when the arc ships.
- `.\test-model-finder.ps1` passes (node page rules + catalog fixtures).

Strike when the page shows a working Load per loadable row and both docs name the feature.