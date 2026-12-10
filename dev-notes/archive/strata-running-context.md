# Clients learn the running Strata size's context

> **Why:** three Strata sizes of Qwen4 share the id `qwen4-35b-a3b-ud-q4_k_xl`; two serve 1M and
> `qwen4-35b-a3b-q8-par3` serves 3 slots of 262,144. Clients hold one entry per id, set to 1M, so on the 3-slot size a
> conversation past 262K gets Strata's 400 and only then compacts (measured 2026-12-10,
> [dev-notes/archive/qwen4-parallel.md](./qwen4-parallel.md#c3)); from about 196K Strata also
> shortens `max_tokens` silently. Each client can be told the running size's limit instead, and 1M stays on the solo
> sizes.
>
> **Sign-off:** with the 3-slot size the last one started, opencode's `strata` entry, Pi's active model and VS Code's
> Strata entry all show 262,144 (VS Code: 229,376 input) without a client restart; after a 1M size starts they show 1M
> again. `.\test-model-finder.ps1` and `.\test-switchboard.ps1` pass.
>
> **Review focus:** a client file rewritten while the client runs a turn (R1 box: live reload on the running service) ·
> Strata started by hand from `run-*.bat`, which skips `start-strata.ps1` (no owner: opencode and VS Code then keep the
> last started size's limit and fall back to the 400 path; Pi reads `/health` and is right anyway) · a client entry
> edited by hand between starts (R3 box: only the one number changes).
>
> **Flow:** lean
>
> **Closed 2026-12-10:** every slice shipped; not yet seen on a loaded 3-slot size (needs Paul's go to start Strata).
>
> **Next:** none, arc complete
> **Branch:** `feat/strata-running-context`

- [~~R1 — opencode follows the size `start-strata.ps1` starts~~ — SHIPPED 2026-12-10](#r1)
- [~~R2 — Pi reads the limit from Strata's `/health`~~ — SHIPPED 2026-12-10](#r2)
- [~~R3 — VS Code's Strata entry follows the started size~~ — SHIPPED 2026-12-10](#r3)

## Traps

- **No session may start Strata or load a model unprompted** (AGENTS.md § Strata). Every box here runs without one:
  opencode and VS Code are checked on their config, Pi against a fake `/health`.
- `~\.pi\agent\models.json` holds an API key and has an uncommitted change that is Paul's: never print the key, never
  commit that file from this plan.
- Git Bash rewrites a leading `/api/...` argument into a Windows path: set `MSYS_NO_PATHCONV=1` before
  `opencode api GET /api/model`.

## Decisions

- (agent's call) **The started size is the source, not a live probe, for opencode and VS Code.** Both read a config
  file and reload it when it changes (opencode 2.4.5: `Config.reload` on a file watch, then `config.updated` reloads
  providers; VS Code: `onDidFilesChange` on `chatLanguageModels.json`; both read from the installed code 2026-12-10).
  `start-strata.ps1` knows the size before the engine is up; `/health` answers only a minute later.
- (agent's call) **Pi reads `/health` itself**, in an extension of ours: Pi loads `models.json` only at start or
  `/reload`, and `pi.registerProvider()` replaces a provider's models in a running session
  (`_refreshCurrentModelFromRegistry`).
- (agent's call) **The Pi extension's source lives in this repo** (`clients\pi\`), loaded by path from Pi's
  `settings.json`, so its test and review sit with the scripts that own the coupling.
- Rejected: a separate `model_name` for the 3-slot size (Strata turns pictures and the draft layer off for a Qwen4 id
  it does not know); per-size front-door entries for Pi and VS Code (each would need the token, and the front door
  swaps engines on a request); an opencode plugin (the config file already carries the limit).

### ~~R1 — opencode follows the size `start-strata.ps1` starts~~ · Opus 5.5 / medium — SHIPPED 2026-12-10 {#r1}

**Status:** done 2026-12-10. opencode 2.4.5's running service showed 262,144 within 2 s of the write and 1,048,576
again after a 1M size was named, with no restart and no `opencode reload`; the script adds ~0.5 s to a Strata start.
- **Ruling:** an unknown or stale size in `logs\strata-size` is silent and leaves the largest context. Why: a removed
  size must not make every later sync warn. If wrong: a typo in `-StrataSize` goes unnoticed until the entry is read.
- **Ruling:** the record is the bare size name, written before the sync, so a failed opencode write still leaves the
  record for the next `sync-opencode.ps1` run.
- **Ruling:** the cache settings are written in a fixed key order. Why: an unordered table swapped `ttl` and `warming`
  between runs, which rewrote the file and reloaded opencode for nothing.
- **Note:** the README and AGENTS.md boxes of all three slices landed in one commit after R3.
**Touches:** `sync-opencode.ps1`, `sync-strata-size.ps1` (new), `start-strata.ps1`,
`tray\tests\sync-opencode.tests.ps1`, `logs\strata-size` (untracked record), `~\.config\opencode\opencode.jsonc`,
README.md, AGENTS.md
**After:** none
**Seam:** `.\test-model-finder.ps1` (runs `sync-opencode.tests.ps1`); `opencode api GET /api/model` on the running
service

- [x] Red test first in `sync-opencode.tests.ps1` § slots: with `-StrataSize big-par3` the shared id's `strata` entry
      has context 262,144 and no 1 s ttl (3 slots: background compaction on); with `-StrataSize big` it has that
      size's context and the ttl; with a size no config has, or none, it keeps the largest context and the ttl rule
      of today. Front-door entries are the same in every case.
- [x] `sync-opencode.ps1` takes `-StrataSize <size>`; its default is the content of `logs\strata-size` when that file
      exists. For an id several sizes share, a named size among them supplies the `strata` entry's context, vision and
      slots; the entry's name is unchanged (a changed name would be a second reload for nothing). The existing tests
      pass `-StrataSize ''` so the real record cannot reach them.
- [x] `sync-strata-size.ps1 -Size <size>` writes `logs\strata-size` and runs `sync-opencode.ps1`.
      `start-strata.ps1` calls it after its refusals (missing files, reserved GPU 0) and before the launch, inside a
      `try` that turns a failure into a warning: a client file must never stop Strata from starting.
- [x] Live reload, on the running opencode service and no model loaded: `.\sync-strata-size.ps1 -Size
      qwen4-35b-a3b-q8-par3`, then `/api/model` shows the `strata` Qwen4 entry at 262,144 with no restart; then
      `-Size` of the size that last ran puts 1M back. Record what the service showed. If it does not reload by
      itself, `sync-strata-size.ps1` runs `opencode reload` after the write, and the box is rerun.
- [x] README § opencode and AGENTS.md (clients: opencode; § Strata sizes) say the entry follows the last started size.

Cancel if the running service shows the old limit after both the file write and `opencode reload`: record it in
README and strike R1 as not possible on 2.4.5.

### ~~R2 — Pi reads the limit from Strata's `/health`~~ · Opus 5.5 / medium — SHIPPED 2026-12-10 {#r2}

**Status:** done 2026-12-10, checked against a fake `/health` only.
- **Ruling:** `pi.registerProvider("strata", { models })` with the registry's own model objects works (compat and the
  other fields survive), so the in-place fallback was not needed. The window follows `/health` both down and up.
- **Ruling:** the test also sends a prompt (the fake has no chat endpoint, so it fails) to show a size change is seen
  at `before_agent_start`; it writes Pi's stdin by hand because a PowerShell pipeline hands a native command its
  input only when the block ends.
- **Ruling:** `~\.pi\agent\settings.json` is committed in Pi's own config repo (`~\.pi\agent`), that file alone.
**Touches:** `clients\pi\strata-context.ts` (new), `tray\tests\pi-strata-context.tests.ps1` (new),
`test-model-finder.ps1` (runs the new test), `~\.pi\agent\settings.json` (the `extensions` path), README.md, AGENTS.md
**After:** none
**Seam:** `pi --mode rpc` (`get_state`) with `PI_CODING_AGENT_DIR` on a temp folder and a fake `/health`

- [x] Red test first, `pi-strata-context.tests.ps1`: a temp agent dir whose `models.json` has a `strata` provider on a
      scratch port with one model at 1,048,576; a fake server answering `/health` with `max_context` 262144 and that
      model id; `pi --mode rpc --provider strata --model <id> -e clients\pi\strata-context.ts`, then `get_state`
      reports `contextWindow` 262144. Second case: `/health` names another model id, and the window stays 1,048,576.
      Third: nothing listens, and it stays 1,048,576 with no error on stderr. The test is skipped with a notice when
      `pi` is not on the PATH.
- [x] `strata-context.ts`: on `session_start`, `model_select` and `before_agent_start`, when the active model's
      provider is `strata`, GET `/health` on the model's base URL origin (1.5 s timeout). When `max_context` is above 0,
      `/health`'s `model` equals the active model's id and the value differs from the model's `contextWindow`,
      re-register the provider with the same models and that one window changed. Any failure leaves the models as they
      are. If `pi.registerProvider` refuses the composed models, the fallback is setting `contextWindow` on the active
      model object, recorded as a ruling.
- [x] `~\.pi\agent\settings.json` loads the extension by its path in this repo (the key per Pi's `docs\settings.md`);
      committed in that repo, that file only.
- [x] README (Pi section) and AGENTS.md (clients: Pi) describe the extension and that Pi's Qwen4 entry keeps 1M in
      `models.json`.

Cancel if no documented or in-place way changes the active model's window in a running session: record what was
tried in README.

### ~~R3 — VS Code's Strata entry follows the started size~~ · Opus 5.5 / medium — SHIPPED 2026-12-10 {#r3}

**Status:** done 2026-12-10. On the real file the 3-slot size changed one line (1,015,808 to 229,376) and a 1M size
put it back byte for byte.
- **Ruling:** the fixture is built inside the test (tabs and CRLF written out) instead of a fixture file. Shared ids
  come from `Get-StrataConfigs`; an entry without `maxOutputTokens` is left alone.
**Touches:** `sync-strata-size.ps1`, `tray\tests\sync-strata-size.tests.ps1` (new), `test-model-finder.ps1`,
`%APPDATA%\Code\User\chatLanguageModels.json`, README.md, AGENTS.md
**After:** R1 (it adds to `sync-strata-size.ps1`)
**Seam:** `.\sync-strata-size.ps1 -Size <size> -VsCodeModels <file>` on a fixture copy

- [x] Red test first: on a fixture `chatLanguageModels.json` (tabs, two Strata entries, a router entry with the same
      number), `-Size big-par3` sets the shared id's `maxInputTokens` to the size's context less that entry's
      `maxOutputTokens`, and every other byte of the file is unchanged; `-Size big` puts the 1M figure back; a size
      whose id no other size shares changes nothing; a missing file is not an error.
- [x] `sync-strata-size.ps1` patches the one number as text (the entry whose `id` is the size's model id and whose
      `url` is on :8411), keeping the file's line endings and encoding, and writes only when the number changes.
- [x] Run for real with `-Size qwen4-35b-a3b-q8-par3` and back: `git diff --no-index` of a copy shows the one line.
- [x] README (VS Code section) and AGENTS.md (clients: VS Code) updated. VS Code's own reload is read from its code,
      not watched: say so.
