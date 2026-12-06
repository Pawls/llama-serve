# Model finder: manage models (storage, columns, search, delete) and prune text-only lanes

> F: is 95% full (98 GB free of 1.9 TB). Paul wants to manage disk use himself from the model finder: see what each
> model costs on disk and where it lives, sort and rearrange columns freely, search by part of a name, and delete a
> model completely without asking an agent. Separately, three text-only GPU 1 lanes go now.
> Sign-off: `.\test-model-finder.ps1` and `.\test-switchboard.ps1` pass; the finder shows sizes that match
> Explorer's for three spot-checked entries; a fixture removal deletes exactly the listed files and edits.
> **Review focus:** hardlinked files (a file in `models\llm\hub` linked into a repo folder) counted once and deleted
> through every link (S2, S4); a file shared by two entries never deleted by removing one (S4); a removal while
> that model is loaded or a switch is in flight is refused (S4); a delete-unused path outside the scanned roots or
> now in use is refused (S5); column state saved before a new benchmark column existed (S3).
> **Flow:** lean
> **Status:** every slice done 2026-12-05 and archived; S1 shipped as PR #41, S2-S5 on `feat/finder-manage`.
> **Next:** none
> **Branch:** S1 `chore/prune-text-lanes` (its own PR); S2-S5 `feat/finder-manage` (one PR), both off `main`

- ~~[S1 — Remove three text-only GPU 1 lanes](#s1)~~ — SHIPPED 2026-12-05
- ~~[S2 — Files, sizes and location in the catalog and page](#s2)~~ — SHIPPED 2026-12-05
- ~~[S3 — Column chooser, two-way sort, fuzzy search](#s3)~~ — SHIPPED 2026-12-05
- ~~[S4 — Delete a model from the page](#s4)~~ — SHIPPED 2026-12-05
- ~~[S5 — Files no model uses](#s5)~~ — SHIPPED 2026-12-05

## Traps

- Model GGUFs in `F:\AI\models\llm\<publisher>\<repo>` are often hardlinks of files in `models\llm\hub`
  (`link-hub-models.ps1`). Deleting one link frees nothing; size and freed-space numbers count a file once by its
  file id, and deletion removes every link.
- A hub blob also has a symlink in `hub\models--*\snapshots\<rev>\<name>` pointing at it (S1 found one for the
  Q4_K_XL file). Deleting the blob leaves that symlink dangling: delete it too, and never count a symlink's size.
- Strata configs live outside the repo (`F:\AI\strata\terminal`, untracked user files); never edit Strata source.
- Two Strata sizes share the model id `qwen4-35b-a3b-ud-q4_k_xl` on purpose: a client entry is removed only when no
  remaining entry has that model id.
- `install-tray.ps1` restarts Paul's tray: say so when a slice runs it.
- Never start an engine or load a model to test; the front door is tested with fake engines (`test-switchboard.ps1`).

## Decisions

- Removal rule (user): delete a lane only when a member of **its own family** bests it; Qwen4-35B-A3B does not
  replace Qwen3.8-27B (a dense Qwen4 27B is awaited for that).
- Removed now (user): `inkling2-mini-text` (`inkling2-mini` has images on the same file; 32K more context is not
  worth a lane), `qwen3.8-27b-single` (no images, no use for BoxelBuilder), `gemma4-26b-a4b-single` (user's pick;
  frees no disk, the two-GPU `gemma4-26b-a4b` uses the same file).
- **Kept: ninfer `qwen38-27b`** (Paul confirmed 2026-12-05, on the agent's recommendation under the family rule). Once
  `qwen3.8-27b-single` goes it is the only Qwen3.8-27B that runs on GPU 1 alone, and it is the fastest single
  stream here (204 t/s code against 57 for the router's two-GPU lanes). No family member with images runs on one
  card, so nothing in its family bests it. It costs ~21 GB (18 GB `.ninfer` + 3.1 GB v0.18.0 build); revisit when
  the dense Qwen4 27B lands.
- Delete in the finder = **full removal** (user): files no other entry uses (every hardlink), the launch definition,
  the tray menu item, the `model-catalog.json` row, and the Pi, VS Code and opencode entries. Permanent delete, not
  the Recycle Bin (the bin frees nothing). The repo is left with uncommitted edits.
- The finder lists files no llama-serve model uses (user), with a warning that LM Studio or ComfyUI may use them.
- Writes go through the front door on :8409 with its token (agent's call: the Load button set that precedent, and
  the front door knows engine state, so it can refuse a removal of what is loaded or switching). The finder server
  on :8407 stays read-only.
- The ninfer `$Inkling` table moves from `start-ninfer.ps1` into `ninfer-profiles.json` (agent's call: removal then
  edits data, not a script, and the tray builds its ninfer menu from the same file instead of a C# table).
- The router keeps a removed preset until its next start; the removal does not restart it (agent's call: a restart
  can evict what Paul runs). The page says so.

Implementation calls (agent's, from the builder check):

- **Preview:** the dialog shows the server's plan: `POST /switchboard/remove {engine, id, dryRun: true}` runs
  `remove-model.ps1 -WhatIf` and returns the same JSON a real removal prints (`delete: [{path, bytes, links}]`,
  `keep: [{path, usedBy}]`, `edits: [file]`, `bytesFreed`, `notes`). The tray runs the script through
  `HiddenScript.StartInfo` like `BuildModelCatalog`, one JSON object on stdout, 120 s timeout.
- **`ninfer-profiles.json`:** `{ "<profile>": { "modelId", "label", "detail", "build": "inkling" | "v018", "file",
  "context", "gpus" ("" = GPU 1), "vision" (default true), "effort" (optional) } }`. `build` maps to
  `$InklingBuild` / `$Build` in `start-ninfer.ps1`; `qwen38-27b` is `"build": "v018"` and still starts through
  run.bat, its `file` used only for sizing. First row is the default.
- **Strata rows in the tray:** a `StrataSizes` row shows only when its `strata-<size>.json` and `run-<size>.bat`
  exist, checked whenever the menu is built.
- **"Loaded" for the front door:** refuse when the router has that preset loaded or loading, when Strata runs that
  size (`IsRunningSize`), when ninfer runs that profile (`RunningNinferModel`), or while any switch runs.
- **`presets.ini` edit:** a section runs from its `[id]` line to the line before the next section's leading comment
  block; its own leading block is the run of `;` lines directly above `[id]` with no blank line between. The file's
  newline style is kept. Pi's `models.json` and VS Code's `chatLanguageModels.json` are JSONC with `//` comments
  (Pi's explain its pins), so a JSON round trip would drop them: remove the entry's text block instead (the
  `"<id>": { ... }` member or the `{ "id": "<id>", ... }` array element with its separating comma and any `//` lines
  directly above it), then check the result still parses. `opencode.jsonc` is generated: remove ids from its
  `providers.*.models` with a hashtable round trip as `sync-opencode.ps1` writes it (S1's one-off did this), or rerun
  `sync-opencode.ps1` from the main checkout.
- **Partial failure:** files are deleted one by one; on the first error it stops, reports what it deleted and the
  error, and makes no config edit. No rollback.
- **`location`:** the router `model` file's folder, Strata `--native`'s folder, ninfer's `file`.
- **Sizes:** no hashing; one handle open per file. If the real build passes 30 s, raise `CatalogBuildTimeout` to
  90 s and record the time.
- **Unused notes:** ninfer `ninfer-*` folders other than the two builds in use and `_download`: "old ninfer build or
  download"; `ninfer-3090\cache\*.pfx` of no profile: "context cache of a removed profile"; under `Strata-data`:
  "in no Strata config; Strata setup may download it again"; under `models\llm`: "LM Studio or another app may use
  it".
- **Columns state:** key `model-finder.columns` with `v: 1`; a saved `sortChosen` sort from `model-finder.filters`
  becomes `{sort, dir: 'desc'}`. Drag a header onto another to insert before it. Search filters only (no ranking),
  in both lists.
- **Page e2e (S4):** a throwaway `[zz-delete-test]` preset pointing at a 1 MB dummy GGUF in the scratchpad, removed
  through the real front door from the page by Playwright; the router is not restarted.

### ~~S1 — Remove three text-only GPU 1 lanes~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-05 {#s1}

Removed `qwen3.8-27b-single`, `gemma4-26b-a4b-single` and `inkling2-mini-text` (36.3 GB freed); PR #41, merged 2026-12-05; tray reinstalled from `main` the same day. Body: [model-finder-manage_SHIPPED.md](model-finder-manage_SHIPPED.md#s1).

### ~~S2 — Files, sizes and location in the catalog and page~~ · Opus 5.5 / medium — SHIPPED 2026-12-05 {#s2}

Disk, Frees and Location columns from per-file sizes counted once by file id (hardlinks, shards, Strata companions); on `feat/finder-manage`. Body: [model-finder-manage_SHIPPED.md](model-finder-manage_SHIPPED.md#s2).

### ~~S3 — Column chooser, two-way sort, fuzzy search~~ · Opus 5.5 / medium — SHIPPED 2026-12-05 {#s3}

One `COLUMNS` table, header sort both ways, a Columns chooser with drag to reorder, fuzzy search; on `feat/finder-manage`. Body: [model-finder-manage_SHIPPED.md](model-finder-manage_SHIPPED.md#s3).

### ~~S4 — Delete a model from the page~~ · Opus 5.5 / high — SHIPPED 2026-12-05 {#s4}

Delete from the page through `POST /switchboard/remove` and `remove-model.ps1`; ninfer profiles moved to `ninfer-profiles.json`; checked end to end through the real front door 2026-12-05; on `feat/finder-manage`. Body: [model-finder-manage_SHIPPED.md](model-finder-manage_SHIPPED.md#s4).

### ~~S5 — Files no model uses~~ · Opus 5.5 / medium — SHIPPED 2026-12-05 {#s5}

The "Not used by llama-serve" list and Context caches, with Delete and Clear through the front door; on `feat/finder-manage`. Body: [model-finder-manage_SHIPPED.md](model-finder-manage_SHIPPED.md#s5).
