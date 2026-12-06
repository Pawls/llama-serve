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
> **Next:** S4's last box (`install-tray.ps1` and the real-front-door removal by Playwright) once `feat/qwen4-35b-a3b`
> has merged (S1 waits only on its tray reinstall after the merge); S5 is done, so nothing else is open
> **Branch:** S1 `chore/prune-text-lanes` (its own PR); S2-S5 `feat/finder-manage` (one PR), both off `main`

- [S1 — Remove three text-only GPU 1 lanes](#s1)
- ~~[S2 — Files, sizes and location in the catalog and page](#s2)~~
- ~~[S3 — Column chooser, two-way sort, fuzzy search](#s3)~~
- [S4 — Delete a model from the page](#s4)
- ~~[S5 — Files no model uses](#s5)~~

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

### S1 — Remove three text-only GPU 1 lanes · Sonnet 5.5 / medium {#s1}

**Status:** done on `chore/prune-text-lanes` except the tray reinstall, which waits for the merge (the tray runs
from the main checkout). 36.3 GB freed (17.6 GB Q4_K_XL, 18.7 GB `inkling2-mini-text.pfx`).
**Touches:** `presets.ini`, `start-ninfer.ps1`, `tray/LlamaTray.cs` (`NinferModels`), `model-catalog.json`,
`tray/tests/fixtures/*` if they name these ids, `README.md`, `AGENTS.md`, `plans/context-and-quality-benches.md`
(A1 is "more context for qwen3.8-27b-single": strike as cancelled), `~\.pi\agent\models.json`,
`%APPDATA%\Code\User\chatLanguageModels.json`, opencode via `sync-opencode.ps1`.
**After:** none.
**Seam:** `.\test-model-finder.ps1` (catalog on the real launch files), `model-catalog.ps1` output.

- [x] Remove `[qwen3.8-27b-single]` and `[gemma4-26b-a4b-single]` with their comment blocks from `presets.ini`.
- [x] Remove the `inkling2-mini-text` row, its header usage line and the text-only comment from `start-ninfer.ps1`;
      its `NinferModels` row from `tray/LlamaTray.cs`.
- [x] Remove the three rows from `model-catalog.json`; their ids from Pi's `models.json` (`modelOverrides` and the
      ninfer provider's model list; do not print the API key) and VS Code's `chatLanguageModels.json`; and from
      opencode (removed from `opencode.jsonc` directly: this branch's `presets.ini` still has the Qwen3.6 presets
      the unmerged Qwen4 branch drops, so `sync-opencode.ps1` from here would add them back).
- [x] Delete `F:\AI\models\llm\unsloth\Qwen3.8-27B-GGUF\Qwen3.8-27B-UD-Q4_K_XL.gguf`, its hub blob and the hub
      snapshot symlink to it, and `F:\AI\ninfer-3090\cache\inkling2-mini-text.pfx`. Free space 104.92 -> 141.19 GB.
- [x] Docs: README model tables, Reserve GPU 0 and Inkling text; AGENTS.md "Reserve GPU 0" and Inkling bullets;
      the context bench plan's A1 cancelled; the Unsloth 3.1 handoff now swaps only Q5_K_XL.
- [x] `git grep` the three ids: only archives, logs, test fixtures (synthetic) and removal notes remain. The tray
      compiles. `.\test-model-finder.ps1`: every check passes except "every real entry has a model-catalog.json
      row", which fails on `main` too (the installed Qwen4 Strata configs have their rows only on the unmerged
      `feat/qwen4-35b-a3b`).
- [ ] After the merge: `install-tray.ps1` in the main checkout (restarts the tray); the ninfer submenu lacks the
      text item. Blocked: #41 merged 2026-12-05, but the main checkout `F:\AI\llama-serve` is on
      `feat/qwen4-35b-a3b` (another session's arc, no PR yet), which does not have #41. Run it once that branch has
      main merged in or the checkout is back on `main`.
- Cancel if: Paul reverses a pick before the PR.

### ~~S2 — Files, sizes and location in the catalog and page · Opus 5.5 / medium~~ {#s2}

**Status:** done on `feat/finder-manage` 2026-12-05 (not merged; S3-S5 follow on the same branch).
**Touches:** `model-sources.ps1`, new `model-files.ps1`, `model-catalog.ps1`, `tray/TrayModelFinder.cs`
(`ModelCatalogSources`), `tray/ModelFinder.cs` (`?rescan=1`), `web/model-finder.js`, `web/model-finder.html`,
`tray/tests/model-catalog.tests.ps1`, `web/model-finder.test.mjs`, `tray/tests/ModelFinderTests.cs`.
**After:** S1.
**Seam:** `model-catalog.ps1 -Out` on fixtures; the page's pure exports under node.

- [x] `model-sources.ps1` returns each entry's paths: router `model`, `mmproj`, `spec-draft-model`; Strata `--pack`,
      `--native`, `--ple-gguf`, `--native-dense-gguf`, `--mtp`, `--expert-profile`, `vision.mmproj`, `qwen4_mtp`;
      ninfer `File` under `F:\AI\ninfer-3090` plus `cache\<profile>.pfx`. A GGUF named `-00001-of-0000N` adds its
      sibling shards. Test on fixtures: shards expand, a missing path is listed with `missing: true`.
- [x] New `model-files.ps1` (dot-sourced): `Get-FileFacts <paths>` returns per file its bytes, a file id
      (volume serial + index, `GetFileInformationByHandle` through one `Add-Type`) and every hardlink path
      (`FindFirstFileNameW`/`FindNextFileNameW`); a folder expands to its files. Test: a fixture file with a
      `New-Item -ItemType HardLink` twin is one id with two paths.
- [x] Catalog entries gain `location` (the folder of the main weights file or the ninfer artifact), `files`
      (`[{path, bytes, links, sharedWith}]`), `bytes` (unique by file id) and `freeBytes` (files no other entry
      shares). Test: two fixture presets sharing a model file each show it in `bytes`, neither in `freeBytes`.
- [x] Catalog rebuild: `ModelCatalogSources` adds the model roots (`F:\AI\models\llm`, `F:\AI\Strata-data\models`,
      `F:\AI\ninfer-3090\models`); `GET /catalog.json?rescan=1` rebuilds whatever the times say (ModelFinderTests
      covers both). The full build stays under the tray's 30 s timeout on the real drive (time it).
- [x] Page columns **Disk** and **Frees** (GB, one decimal, tooltip with exact bytes) and **Location** (path,
      tooltip lists every file); `formatBytes` is a tested pure export.
- Cancel if: hardlink lookup needs admin rights (then report and size by path only).

Verified 2026-12-05: `.\test-model-finder.ps1` passes except the known "every real entry has a model-catalog.json
row" (the Qwen4 rows are on the unmerged `feat/qwen4-35b-a3b`). The real build, sizes included, took 0.9-1.7 s, so
`CatalogBuildTimeout` stays 30 s. `FindFirstFileNameW` lists hardlinks without admin rights (10 multi-link files under
the three roots). The tray compiles (into the scratchpad; not installed, since the tray runs from the main checkout).
Playwright on the worktree's `web/` with a real catalog: no page errors, and sizes match `ls -l`: `qwen38-27b`
18,982,458,624 bytes, `qwen3-coder-30b` 18,556,689,568, `inkling2-mini` 37,711,731,339 (its `.ninfer`,
17,230,821,888, plus its 20,480,909,451-byte `.pfx`). Explorer itself was not opened.

- **Ruling:** shard expansion lives in `model-files.ps1` (`Expand-Shards`), not `model-sources.ps1`, so
  `sync-opencode.ps1`, which dot-sources the latter, touches no model file. Only a `-00001-of-` name expands: Qwen4's
  `--ple-gguf` is shard 2 alone, and its shard 1 (the 25 GB conversion input) is not in use.
- **Ruling:** Strata also counts `tokenizer` (the only reference to `packs\inkling-2-mini-sq-20`), Inkling's
  `--vision <file>`, and `expert_profile_save` (relative to the clone root, where `run-*.bat` cd to). Not counted:
  `custom_source` (the folder a custom build came from) and `vision.model` (repeats `--native`).
- **Ruling:** a ninfer `cache\<profile>.pfx` and a Strata `expert_profile_save` file count only when they exist and
  are never listed missing: both appear only after a first run.
- **Ruling:** `qwen38-27b`'s file is `models\qwen3_8_27b.ninfer` (run.bat's `ARTIFACT` under the `NINFER_MODEL_DIR`
  that `start-ninfer.ps1` sets), on `$NinferQwen.File` until S4 moves it to `ninfer-profiles.json`. `Get-NinferDir`
  reads `$NinferDir` from the script; the fixture gained that line.
- **Ruling:** `?rescan=1` rebuilds whatever the times say (a file grown deep in a model folder moves no source's
  time). The page does not ask for it yet; S4's reload after a removal is its first user.
- **Ruling:** sizes are binary GB, as Explorer labels them (`formatBytes`). A missing file stays in `files` with
  `missing: true` and `bytes: 0`; the Qwen3.6 presets still on `main` show 0.0 GB with both files missing.
- **Note (for S5):** an engine reads some files no config names: the Inkling Strata folder's `dflash2.safetensors`
  (the DFlash 2 drafter, 551 MB), `tokenizer.json`, `config.json` and `chat_template.jinja`, and the `*.done` marker
  beside each download. The unused scan must not offer them for deletion: skip `.done` files, and treat files beside
  a used `--native` in a Strata model folder as in use, or list them with a "Strata may read it" note.
- **Note (for S5):** `F:\AI\strata\terminal\data\expert-profile.bin` is shared by three Strata sizes and lies outside
  the scanned roots; `F:\AI\Strata-data\mtp\rt` is shared by three sizes too.

### ~~S3 — Column chooser, two-way sort, fuzzy search · Opus 5.5 / medium~~ {#s3}

**Status:** done on `feat/finder-manage` 2026-12-05 (not merged; S4-S5 follow on the same branch).
**Touches:** `web/model-finder.js`, `web/model-finder.html`, `web/model-finder.test.mjs`, README § Using the model finder.
**After:** S2.
**Seam:** the page's pure exports under node; a Playwright screenshot of the page from `logs` fixtures.

- [x] One `COLUMNS` table (key, label, numeric, value, cell) drives the header and rows; the name column is fixed
      first. The **sort** `<select>` goes: clicking a header sorts by it, clicking again flips the direction
      (numbers start descending, text ascending), `aria-sort` set; missing values sort last both ways.
      `sortModels(entries, key, dir, families)` tested for both directions and missing values.
- [x] A **Columns** button opens a panel listing every column (benchmarks included) with a checkbox and up/down
      buttons; headers can also be dragged to reorder. State `{order, hidden, sort, dir}` in `localStorage`;
      `mergeColumnState(saved, available)` keeps saved order, appends new columns, drops gone ones (tested).
      Default until Paul picks: today's columns and order, sorted by the most-reported benchmark.
- [x] A search field above the table: `fuzzyMatch(query, entry)` matches when every space-separated word is a
      case-insensitive subsequence of id, model id, description, family or location (tested: `q4 qwen` finds
      `qwen4-35b-a3b-ud-q4_k_xl`, `ink swft` finds `inkling2-mini-swift`, `zzz` finds none). It filters both lists.
- [x] Playwright screenshot at 1440 px and 900 px: header, chooser open, search active.

Verified 2026-12-05: `node --test web/model-finder.test.mjs` 52/52; `.\test-model-finder.ps1` passes except the known
"every real entry has a model-catalog.json row". Playwright on the worktree's `web/` with a catalog built from the real
launch files, 18 checks, no page errors: default sort GPQA Diamond descending; Context click descending then
ascending; Location starts ascending; hiding Engine, moving Disk up (focus stays on the moved row's button), dragging
Frees onto Context (lands just before it) all survive a reload; Escape closes the panel; `ink swft` finds only
`inkling2-mini-swift`; `zzz` shows "No model matches the search."; reset restores every column; an old picked sort in
`model-finder.filters` carries over.

- **Ruling:** cells are data, not DOM: each column's `cell(e, families)` returns `{text, className, title, href}`
  and the page turns it into a `<td>`, so the table stays importable and testable under node. The name column has no
  `cell`: the page draws it with its Load button.
- **Ruling:** a migrated old sort keeps the column's own first direction (name ascending, the rest descending), not
  `desc` for all, since that is what the old page showed. It is read from `model-finder.filters` until the column
  state is first changed, then lives in `model-finder.columns`. The old `sort`/`sortChosen` keys are no longer written.
- **Ruling:** the column state is fitted to the catalog's columns on each catalog load and saved only on a user
  change, so a saved benchmark column or sort is not lost while the catalog is still loading.
- **Ruling:** a description matches a search word by word start, not letters in order: "ink" is in order inside
  "thinking", and `ink swft` found three Swift lanes besides `inkling2-mini-swift`. Id, model id, family and location
  keep the letter-order match. The search is not saved between visits.
- **Ruling:** headers are rebuilt only when the columns or the sort change, so the 5 s status poll neither takes
  focus off a header nor drops a drag in progress. Images sorts like a number (models that read images first).

### S4 — Delete a model from the page · Opus 5.5 / high {#s4}

**Status:** in progress on `feat/finder-manage` (boxes 1-4 done 2026-12-05; the last waits on the Qwen4 arc's merge).
**Touches:** new `ninfer-profiles.json`, `start-ninfer.ps1`, `model-sources.ps1` (reads it), `sync-opencode.ps1`,
`tray/LlamaTray.cs` (ninfer menu from the file, Strata rows without a config hidden, menu rebuild after a removal),
new `remove-model.ps1`, `tray/Switchboard.cs` + `tray/TraySwitchboard.cs` (`POST /switchboard/remove`),
`web/model-finder.*`, new `tray/tests/remove-model.tests.ps1`, `tray/tests/SwitchboardTests.cs`,
`test-model-finder.ps1`, README, AGENTS.md.
**After:** S2.
**Seam:** `remove-model.ps1 -Engine <e> -Id <id> [-WhatIf]` (every path a parameter); `POST /switchboard/remove`.

- [x] `ninfer-profiles.json` holds every ninfer profile (the `$Inkling` rows plus `qwen38-27b` as a run.bat
      profile, with label and detail); `start-ninfer.ps1`, `model-sources.ps1` and the tray read it; the `$NinferQwen`
      constant and the C# `NinferModels` table go. `start-ninfer.ps1 -Model inkling2-mini -WhatIf`-style dry check
      prints the same command line as before (compare strings).
- [x] `remove-model.ps1` computes the plan from the catalog code (S2), and with no `-WhatIf` deletes every link of
      each unshared file, then removes the launch definition (router section with the comment block above it;
      Strata `strata-<size>.json`, `run-<size>.bat` and log; ninfer profile row), the `model-catalog.json` row,
      the Pi and VS Code entries when no remaining entry has the model id, then runs `sync-opencode.ps1`. Prints
      JSON: deleted paths, bytes freed, edited files, notes. Tests on a temp copy of fixtures: shared file kept,
      hardlink twin deleted, each edit exact, `-WhatIf` deletes nothing.
- [x] Front door `POST /switchboard/remove {engine, id}` (token, CORS as for load): refuses 409 while that entry is
      loaded or a switch runs, else runs `remove-model.ps1`, rebuilds the tray menus and returns its JSON. Tests
      with fake engines: no token 401, loaded 409, success 200.
- [x] Page: a **Delete** button per row (disabled while loaded); its dialog lists files to delete with sizes and
      links, files kept and the entry that keeps each, the config edits and the router-restart note; the confirm
      button reads "Delete 17.6 GB". After success the catalog reloads.
- [ ] `install-tray.ps1` (restarts the tray); a removal of a fixture preset through the real front door from the
      page, driven by Playwright, against a throwaway preset section added for the test and a dummy file.

- **Note (2026-12-05, stopped mid-slice at the context line):** done: `ninfer-profiles.json` (start-ninfer.ps1 prints
  the same six command lines as before through its new `-WhatIf`; sync-opencode's output is unchanged; the catalog
  differs only in ninfer entry order), the tray's ninfer menu from it (`NinferModel.Load`, `FillNinferMenu`,
  `ReloadModelLists`), Strata rows hidden without both files (`StrataSize.Installed`), the front door's
  `/switchboard/remove` (110/110 switchboard tests) and the tray host (`RemoveBlocker`, `RunRemoveScript`; compiles,
  not run). **Next: `remove-model.ps1` test first** (`tray/tests/remove-model.tests.ps1`, run from
  `test-model-finder.ps1`), then the page, then README/AGENTS.md (both still describe the `$Inkling` table in
  start-ninfer.ps1 and the C# `NinferModels`). The host expects the script to print one JSON object on stdout in both
  modes, exit 0 on success, and on failure exit 1 with `error: {message, type}` beside what it did (`deleted`).
- **Ruling:** the front door answers a preview (`dryRun`) at any time; only a real removal is refused while a reply or
  switch runs (409, no queueing: `switchLock.Wait(0)`). The tray adds its own 409s: any engine starting or stopping,
  the router's loaded or loading preset, and a Strata or ninfer entry whose id the running engine serves (or any of
  that engine's entries while its model id is not known yet).
- **Ruling:** ids reach the script's command line, so the front door accepts only `^[A-Za-z0-9][A-Za-z0-9._-]*$` and
  the three engine names (400 otherwise; tested with a quote and a path).
- **Ruling:** `ninfer-profiles.json` adds `modelId`, `label` and `detail` (the menu's text) to the planned keys; the
  opencode name still comes from an Inkling artifact's file name, else the label without "on GPU 1". It is edited by
  removing the profile's text block (the same JSONC block removal Pi's file needs), not a JSON round trip.
- **Ruling (for remove-model.ps1):** remove the Pi and VS Code entries per engine, not file-wide: Pi's `llama.cpp`
  `modelOverrides`, `strata` and `ninfer` providers; VS Code's "llama.cpp Router", "Strata" and "ninfer" groups.
  The ninfer `qwen38-27b` and the router preset `qwen3.8-27b` share a model id, and Pi's `unsloth` and `litellm`
  providers hold ids this repo does not own. A `//` comment directly above a removed member goes with it only when no
  sibling follows it without a blank line (Pi's comments head groups of pins).
- **Note (2026-12-05, second session):** `remove-model.ps1` and the page are done. `tray\tests\remove-model.tests.ps1`
  (run by `test-model-finder.ps1`) passes 38 checks on temp fixtures, each run a child pwsh whose stdout must parse as one
  JSON object; a mutation of the comment rule fails 5 of them. `-WhatIf` against the real files (read only) took 1.0-1.4 s
  and answered as expected: `qwen3.8-27b-nopreserve` frees nothing (both files shared with two presets), the Q4 Qwen4
  size frees 34.8 GB and keeps the mmproj the Q8 size uses (Pi and VS Code keep the shared id), `inkling2-mini-swift`
  frees 35.2 GB, of which 19.8 GB is its `.pfx` cache. The page passed 15 Playwright checks against a stubbed front
  door (scratch script, not in the repo): preview, confirm with the token, rescan, a 409 shown in the dialog. README
  and AGENTS.md describe the Delete button and `ninfer-profiles.json`. Left: the last box, after the Qwen4 merge.
- **Ruling:** a Strata removal also deletes `strata-<size>.json.bak` (`start-strata.ps1`'s copy of that config).
- **Ruling:** emptied folders go, walking up from each deleted file, but never one less than four levels below the
  drive root (`F:\AI\models\llm`, `F:\AI\Strata-data\packs` and their peers stay).
- **Ruling:** the last ninfer profile is refused (`last_profile`): the catalog builder and `start-ninfer.ps1` need one.
- **Ruling:** a `//` block directly above a removed JSONC item goes with it unless the next sibling starts on the very
  next line; a comment or blank line in between means the next sibling has its own heading.
- **Ruling:** every config edit is computed and parsed strictly (System.Text.Json, comments skipped, no trailing commas)
  before the first delete, so a bad edit stops the removal with nothing gone; the preview lists the same edits.
- **Ruling:** `-WhatIf` is a plain switch, not `SupportsShouldProcess`, so a preview cannot leak into the scripts the
  removal calls (`model-catalog.ps1`, `sync-opencode.ps1`).
- **Ruling:** the page's Delete is not blocked by Reserve GPU 0 or a missing tray menu item (removing needs no GPU),
  only by the front door's reach and the entry being loaded or loading; after a delete it reloads `catalog.json?rescan=1`.

### ~~S5 — Files no model uses · Opus 5.5 / medium~~ {#s5}

**Status:** done on `feat/finder-manage` 2026-12-05 (not merged; waits with S4's last box).
**Touches:** `model-catalog.ps1`, `model-files.ps1`, `remove-model.ps1` (`-UnusedPath`),
`tray/Switchboard.cs` + `TraySwitchboard.cs` (`POST /switchboard/delete-unused`), `web/model-finder.*`, tests.
**After:** S4.
**Seam:** catalog `unused` list; `remove-model.ps1 -UnusedPath <p> [-WhatIf]`; `POST /switchboard/delete-unused`.

- [x] Catalog `unused`: under `F:\AI\models\llm` each `<publisher>\<repo>` and `hub\models--*` folder, under
      `F:\AI\Strata-data` each child of `models`, `packs`, `mtp`, under `F:\AI\ninfer-3090` each child of `models`,
      `cache` and each build folder, that holds no file (by file id) any entry uses; a partly used folder lists its
      unused files instead. Each with bytes and a note (rollback copy, conversion input, other apps may use it).
      Test on fixtures.
- [x] `-UnusedPath` deletes only a path the fresh scan lists as unused (else exit 1). Front door endpoint like S4.
- [x] Page section **Not used by llama-serve**, sortable by size, with Delete and the same confirm dialog.
- [x] **Context caches:** `F:\AI\ninfer-3090\cache\<profile>.pfx` of a profile that still exists is in use, so the
      unused scan skips it, yet together they held 65 GB on 2026-12-05 (up to ~20 GB each, `--host-cache-mib 20480`).
      The catalog adds `caches: [{profile, path, bytes}]`; the page lists them in their own **Context caches** rows
      with a **Clear** button ("loses nothing permanent: the next long conversation reads its prompt again"). The
      front door refuses a clear while ninfer runs (409), because a running ninfer writes its cache on shutdown.
      Clearing goes through `remove-model.ps1 -CachePath <p>`, which accepts only a `.pfx` in that folder. Test:
      a fixture cache is listed, cleared, and a path outside the folder is refused.
- [x] README § Using the model finder documents storage, columns, search, delete and the unused list.

- **Note (2026-12-05):** fixtures in `model-catalog.tests.ps1` (14 unused rows, their total, caches, the Strata companions),
  `remove-model.tests.ps1` (preview, folder and file deletion through every link, the `.done` marker, five refused
  paths, four refused cache paths, a clear), `SwitchboardTests.cs` (131/131) and `model-finder.test.mjs` (60/60). A
  scratch Playwright run against a stubbed front door passed 17 checks (sort both ways, Delete and Clear dialogs,
  Clear off while ninfer runs, rescan); S4's own check still passes. The real catalog build took 0.8-1.7 s with no
  change to the 30 s timeout, and listed 38 rows holding 354.1 GB (each file once; largest:
  `HauhauCS\Qwen3.8-27B-...-MTP` 33.2 GB, `ninfer-3090\models\inkling2-q8kxl` 23.7 GB, Inkling's v1 `.strata`
  19.3 GB, the only Strata-data rows besides its 0.6 GB v1 picture reader) and four caches of 50.3 GB. Nothing real
  was deleted. The tray compiles (to the scratchpad); not installed.
- **Ruling (after a side review):** `Strata-data\mtp` is not scanned: setup rebuilds `mtp\rt` from `mtp-q2_0.gguf`
  and `tensors` and downloads them when missing (`setup.py` 13361-13380, `mtp_corrupt`), so deleting them frees space
  only until the next update. A GGUF shard whose set has a shard in use counts as in use (Qwen4's UD-Q4_K_XL shard 1,
  24.7 GB, run by no config but part of setup's install); it is still not sized or deleted with its entry.
- **Ruling:** each row's bytes are what deleting it frees, so a hub blob and its repo-folder link show the same file
  in two rows; the catalog's `unusedBytes` counts each file id once, and the list's heading shows that.
- **Ruling:** two routes, `/switchboard/delete-unused` and `/switchboard/clear-cache`, share one handler and one host
  method `DeletePathAsync(kind, path, dryRun)` with S4's busy rule (`RunDeletionAsync`). A path passes only as a
  drive-letter path with no quote, control character or trailing backslash (safe inside the quotes the tray puts
  round it); the script decides the rest against a fresh scan, so the page's list is never trusted.
- **Ruling:** a cache stays one of its profile's files too, so removing a profile still deletes its cache; `caches`
  is an extra view, and an orphan `.pfx` is an unused row.
- **Ruling:** an unused file row needs 1 MiB or more, whether a candidate itself or inside a partly used folder
  (configs, readmes, `.done` markers are not worth a row); a wholly unused folder is a row at any size. `xet` and loose
  files in `models\llm` are not scanned. Deleting a file row also deletes its `<file>.done`; deleting a folder row
  removes what is left in it (symlinks, empty folders) and walks up through emptied parents with S4's floor.
- **Ruling:** the S2 note's companions (`dflash2.safetensors`, `tokenizer.json`, `config.json`,
  `chat_template.jinja` beside a `--native` file) count as that Strata size's (`$StrataCompanions` in
  `model-sources.ps1`), so they are sized with it, removed with it and never offered as unused. Inkling's v1
  `.strata` files appear only in `args_written` (setup's record), so they are listed as unused.
- **Ruling:** build folders go by name: every `ninfer-*` folder but `$Build` and `$InklingBuild` (read from
  `start-ninfer.ps1` by `Get-NinferBuilds`), plus `_download`, sized without file ids.
- **Ruling:** Clear is refused while ninfer is in any state but Stopped or its process runs; unused deletions need no
  engine check (no engine uses them by definition), only S4's no-reply-or-switch rule.
- Fixed on the way: `showHeaders` rewrote every `<thead>` on the page; it now rewrites only the two model tables.
