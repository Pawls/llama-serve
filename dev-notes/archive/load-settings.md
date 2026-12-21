# Plan: change a model's settings when loading it (tray and model finder)

> **Flow:** lean
>
> **Done means:** from the tray or the model finder you can load any router preset, Strata size or ninfer profile with
> changed settings, for that load only or saved as its default. Anything that differs from llama-serve's built-in
> values is marked, and one button restores them. A model that does not fit in VRAM fails to load and says so; it never
> runs slowly in silence. `presets.ini`, the Strata configs and `ninfer-profiles.json` are
> never edited by this feature.
>
> **Review focus:** a settings load killing a running reply (S2) · a value reaching a command line unchecked (S1, S2) ·
> a one-load change leaking into a later normal load (S2) · ninfer's saved context cache lost to a changed load (S1) ·
> a client left on the old context after a save (S1)
>
> **Next:** none, arc complete · **Branch:** `feat/load-settings` off the current branch head, one PR. PR #77 merged without its last
> two commits (`3b01015`, `77712a0`: ninfer's 30m cache ttl for opencode, the tray re-reading edited model lists). Both
> touch files this arc edits, so this PR carries them to main and says so.

## Context

Trying another context, micro-batch or drafter length today means editing a launch file by hand and restarting. The
trigger was Glimmer Q4, which leaves 1,767 MiB of GPU 1 unused with no quick way to try using it. Paul chose: changes
last one load, plus a Save; a visible mark when values differ from the defaults; a button back to the built-in ones.

## Design

- **Three layers, later wins:** built-in (the launch files, untouched) → saved (`load-settings.saved.json`, untracked,
  beside `tray-settings.json`) → this load only (a file the tray writes and passes to the start script by path). "Restore defaults" deletes the saved row. A
  value equal to the built-in one is never stored, so "differs from default" is simply "a stored row exists".
- **Finder:** every row gets a **Settings…** button beside Load. No toggle is needed there.
- **Tray:** a ticked item, **Choose settings before loading**, makes a click on any model open the dialog first. Off, a
  click loads with the saved settings as today.
- **Dialog (same in both):** common settings first (context, micro-batch, drafter, effort, KV format, VRAM reserve, sampling),
  the rest under "All settings". Each row shows the current value, the built-in value when it differs, and its own
  reset. Buttons: **Load once**, **Save as default** (does not load), **Restore defaults**, Cancel.
- **Marks:** finder badge `custom` (saved) or `custom, this load`, with old → new values in the tooltip; the tray adds
  `(custom settings)` to the model's item and to the engine row.
- **Only listed settings can change.** `load-settings.json` (tracked) lists each one: engine, key, label, type, range or
  choices, hint, common or not. Paths, ports, hosts, devices/GPU choice, `exe`, `before_load` and `env` are not in it:
  the front door is reachable from the network, and Reserve GPU 0 relies on the device lines.

## Traps

- **llama.cpp router:** `GET /models?reload=1` re-reads the preset file and unloads only a running model whose preset
  changed (checked in b13494's `server-models.cpp`). No router restart needed, but the router must have been started on
  the generated file, not on `presets.ini`.
- **Strata:** `args` that differ from `args_written` count as set by hand, and `user_args` beats `args`. So write a changed
  flag into `args` and remove it from `user_args`. The generated config must keep the name `strata-<size>.json`: the
  tray reads the running size from the command line.
- **ninfer:** a changed KV format invalidates the `.pfx` cache, so a changed load passes no `--prefix-cache-file`, as
  `-Build` already does. Saved changes keep it: the cache is lost once at most, then warms again.
- **When a model is too big (measured 2026-12-20, driver 621.47, GPU 1):** alone on a card, CUDA refuses with out of
  memory and the load fails by itself. When another program holds VRAM, both get their memory and Windows evicts one of
  them. The evicted process shows it: `GPU Process Memory` Total Committed less Local Usage less Non Local Usage is 0 for
  a model that fits (Glimmer Q4 at 262K and 512K) and was 3,978 MiB for a process 4 GiB of which was pushed out. Free
  VRAM says nothing, and desktop apps always show a gap, so only the engine's own process counts. Pinned RAM (Strata,
  ninfer) should land in Non Local Usage: confirm it in S4's live check.
- C# 5 only. `test-switchboard.ps1` names its source files, so add the new one there. An `ISwitchHost` change needs
  `FakeHost` changed in the same commit.
- Pi's `models.json` holds an API key: patch by text, never print it.
- [catchall-test-engine.md](../../plans/catchall-test-engine.md) (not started) edits the same tray files.

## What the build changed from the plan

- `start-router.ps1` takes no `-Settings`: a running router reloads its presets, so only `write-router-presets.ps1` does.
- The effort rule for router presets moved to `Get-RouterEfforts`; Strata's and ninfer's levels are in `load-settings.json`.
- Two faults only the live run showed: `write-router-presets.ps1` failed when `tray-settings.json` lacked an option, which kept
  the router from starting; and a poll that began before a reload reported the old model as loaded.
- Live on GPU 1: `muse-glimmer-1.5-q4`, `inkling2-mini-swift` and `qwen4-35b-a3b-ud-q4_k_xl`, each once changed and once back.
  Not run live: two-GPU models, the tray dialog's clicks (its form was driven in a test program).

## Slices

### ~~S1 — Settings layers and the launch scripts~~ — SHIPPED 2026-12-20 {#s1}

**Touches:** new `load-settings.json`, `load-settings.ps1`, `write-router-presets.ps1`; `model-sources.ps1`,
`model-catalog.ps1`, `start-router.ps1`, `start-strata.ps1`, `start-ninfer.ps1`, `sync-strata-size.ps1`,
`sync-opencode.ps1`, `remove-model.ps1`, `.gitignore`, `test-model-finder.ps1`, `tray/tests/*.tests.ps1`. **Seam:** the scripts, on fixtures. Red tests first.

- [x] `load-settings.ps1`: functions to read the layers and apply them to a preset section, a Strata config and a ninfer
  profile. Keys are flags (`--spec`) or dotted paths (`sampling.temperature`,
  `chat-template-kwargs.reasoning_effort`). Each engine has its own writer: the router's edits the JSON inside the ini
  value, ninfer's splits and rejoins its `args` string. Types are integer, decimal, on/off or a listed choice, never free
  text, since ninfer's flags reach `cmd /c`. An unlisted key or a value out of range throws, naming it.
- [x] Effort choices follow the model: move the level rule in `sync-opencode.ps1` into `model-sources.ps1` and use it in
  both; Flash-Next never offers `xhigh`.
- [x] Router: `write-router-presets.ps1` takes over the generation in `start-router.ps1` (idle, Reserve GPU 0) and adds the
  layers. It always writes `logs\presets.run.ini`, atomically through `Set-FileText`, and the router always runs on it.
- [x] Strata: with changes, `start-strata.ps1` writes `logs\strata-run\strata-<size>.json` and a `run-<size>.bat` whose
  config path is replaced, and runs that. It throws if the path is not found. Without changes it runs as today.
- [x] ninfer: changes to context, effort, images and `args` flags go through the profile row; `-WhatIf` shows them.
- [x] New parameter on the start scripts and `write-router-presets.ps1`: `-Settings <file>`, the one-load layer. A start
  without it uses built-in plus saved only, so a hand start is never affected by an old one-load change.
- [x] Catalog: each entry gains `settings` (key, built-in value, saved value) and the list's fields; `context` and
  thinking show the saved value. The new files join `ModelCatalogSources`.
- [x] A saved context reaches every client: opencode through `model-sources.ps1`, VS Code by the text patch in
  `sync-strata-size.ps1`, made a shared function, and Pi by a new patch of the same kind where its entry holds a
  context (Pi already follows Strata through `/health`). The tray runs the sync after a save or restore. A Strata
  one-load context goes to the clients too (`sync-strata-size.ps1 -Context`), as a size's does now.
- [x] `remove-model.ps1` drops the model's saved row.
- [x] `.\test-model-finder.ps1` green. With no saved file, the generated presets match `presets.ini` and the Strata and
  ninfer commands are identical to today's.

### ~~S2 — Front door and tray engine logic~~ — SHIPPED 2026-12-20 {#s2}

**Touches:** new `tray/LoadSettings.cs` (validation, saved file); `tray/Switchboard.cs`, `tray/TraySwitchboard.cs`,
`tray/LlamaTray.cs`, `tray/TrayModelFinder.cs`, `tray/tests/SwitchboardTests.cs`, `test-switchboard.ps1`. **After:** S1.
**Seam:** HTTP on the front door.

- [x] `POST /switchboard/load` takes `settings`; a bad key or value answers 400 with the reason and starts nothing.
  Without `settings` it loads the saved defaults, replacing a running one-load change.
- [x] `POST /switchboard/settings` saves a model's changes; an empty set restores the defaults. Same token. It never
  touches a running model: the change applies at its next load, and the answer says so.
- [x] `LoadSettings.cs` checks against the same `load-settings.json`, for an early 400 and the dialog; the scripts check
  again and have the last word. It uses no WinForms, so the test build can include it.
- [x] A chat request naming a model uses whatever settings it runs with; it never forces a reload.
- [x] A load that changes the settings of the model in use waits for its running replies (`PrepareAsync` lets same-model
  requests run together today, so it needs an exclusive wait). A load that changes nothing answers ready at once.
- [x] Router: write the file, `?reload=1`, then load. When the changed model is no longer loaded, the next poll restores
  the file, so a client's later request gets the defaults. Never restore while that model is still loaded: the reload would unload it. A
  router whose command line does not name the generated file is restarted (read as `StrataServerScript` reads Strata's).
- [x] Strata and ninfer: compare the wanted settings with those recorded at start (kept in `logs\`, so a relaunched tray
  knows them) and replace the running server when they differ, through the existing stop and start methods.
- [x] **Does it fit** (Paul, 2026-12-20): after every load the tray sees finish, whoever asked for it and with default
  settings too, it reads that gap for the engine's process. Over 256 MiB it unloads the model, fails the load with the
  reason (front door and finder show it) and notifies. While a model stays loaded it looks again every 10 s and notifies
  once if the gap opens later (another program took the card); it does not unload then, since a reply may be running.
- [x] `/status.json` reports the running model's differing settings, also after a tray restart.
- [x] `.\test-switchboard.ps1` green.

### ~~S3 — Finder: Settings dialog and badges~~ — SHIPPED 2026-12-20 {#s3}

**Touches:** `web/model-finder.html`, `web/model-finder.js`, `web/model-finder.test.mjs`. **After:** S2.

- [x] Settings… button, dialog and badges as in Design, built on the page's own `dialog`, `callDoor` and `load`. The row
  logic (what differs, what to send) is pure exports tested under node.
- [x] It warns below 262,144 tokens of context, and says that a one-load context on the router or ninfer is not passed
  on to clients.
- [x] A disabled Load (front door off, GPU 0 reserved) also disables Load once, with the same reason.
- [x] Checked by Playwright screenshots at desktop and phone width against a fixture catalog and a fake front door.

### ~~S4 — Tray dialog, live check, docs~~ — SHIPPED 2026-12-20 {#s4}

**Touches:** new `tray/LoadSettingsDialog.cs`; `tray/LlamaTray.cs`, `README.md`, `AGENTS.md`. **After:** S2.

- [x] A native dialog (as `MemorySaverPicker` is), so it works with the front door off. It reads the same catalog,
  rebuilt first when stale, and uses `LoadSettings.cs`.
- [x] The toggle is kept in `tray-settings.json` (`ChooseLoadSettings`); marks as in Design.
- [x] `install-tray.ps1` builds and restarts the tray; the first settings load moves the router to the generated file.
- [x] Live, only if `nvidia-smi` shows GPU 1 idle and no engine in use; GPU 0 is not touched. One model per engine on
  GPU 1 (`muse-glimmer-1.5-q4`, `qwen4-35b-a3b-ud-q4_k_xl`, `inkling2-mini-swift`): load once with one changed value, see
  it in the engine's log, load normally, see the default back. Check spill and `retrying without pipeline`, then leave
  the engines as found.
- [x] README (a section and the tray menu table) and AGENTS (moving parts, script tests).

## Verification

`.\test-model-finder.ps1`, `.\test-switchboard.ps1`, the page screenshots, then S4's live check. If GPU 1 is busy, the
live check moves to the overnight handoff and the PR says so.

## Not in this arc: goes in the closing handoff, to run overnight

1. **ninfer-all research first:** read the releases after the installed `2026-12-14.6` for Muse work (`2026-12-19.6` ran
   Glimmer NVFP4 at 52-61 tok/s against the router's 63-82). If promising, A/B the newest build against the router.
2. **Then "test both" for Glimmer Q4 on the router**, using this feature: 320K and 384K context (384K left 679 MiB), and
   micro-batch 1024 and 2048 at 262K. 3 interleaved runs per arm; a near-full prompt plus an image for the peak; no spill.
   Paul reads the result before the preset changes.

## Execution

Follow the lean flow: copy this plan to `plans/load-settings.md` in the first commit, S1 to S4, gate, PR, review, then stop
at the merge with the handoff above. The saved file, the Restore button and the marks cover one user; nothing here is
per-user, which can change later.
