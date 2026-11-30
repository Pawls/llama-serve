# Plan: the model finder, a web page that filters the models down to the ones that fit

> **Why:** Paul wants to pick a model by what he needs (this much context, images or not, one GPU or two) and see
> the strongest one first, from this PC and from the Linux laptop. Today that answer is spread over README.md
> § The models, the Strata and ninfer sections and three config formats. The tray serves one page that reads the
> same files the engines start from, so the list never drifts from what actually runs.
>
> **Done means:** the tray menu opens the page; from the laptop it answers at `http://<PC>:8407/` with the router
> shared on the network; the context slider and number field, the images toggle and the other filters drop the
> entries that do not fit; any benchmark column sorts the list, each with a plain-words line on what a higher score
> means; and every vision model that reaches more context without its picture reader has a measured text-only
> preset built from files already on disk.
>
> **Review focus:** a context or images flag that disagrees with what its engine starts with (S1: the real-files
> catalog box) · the page reachable from outside the home network and Tailscale (S2: the firewall box) · a
> benchmark score with no source or from another model size (S3: the source box) · a text-only preset that loads
> but spills under WDDM (S4: the `nvidia-smi` box) · a new download to make room (S4: the no-download box).
>
> **Next:** none: every slice shipped; archived 2026-11-30 after Paul's laptop check (plain http over Tailscale).
>
> **Branch:** per slice, `feat/model-finder-<slice id>` off `main`, one PR each
>
> **Lanes:** A: S1→S2→S3 · B: S4 (after S1; bench sessions Paul starts)
>
> **Flow:** lean

- [~~S1 — The catalog, the page and the tray item, on this PC~~ — SHIPPED 2026-11-27](#s1)
- [S2 — Reachable from the laptop](#s2)
- [~~S3 — Benchmark scores, sortable, each explained~~ — SHIPPED 2026-11-27](#s3)
- [~~S4 — Text-only presets where dropping the picture reader buys context~~ — SHIPPED 2026-11-30](#s4)

## Traps

- **Facts come from the launch files, not from a second list.** Context, images, GPUs and the engine are read from
  `presets.ini`, the Strata configs and `start-ninfer.ps1`, through `model-sources.ps1` (the reads
  `sync-opencode.ps1` already does). Only what no launch file holds (descriptions, measured speeds, code-only
  drafters, thinking for Strata and ninfer, benchmark scores and their sources) lives in `model-catalog.json`.
- **Lanes of one model share its scores.** A `-dflash`, `-mtp` or `-nopreserve` preset gives the same model's
  answers; only speed (or the prompt) changes. Benchmarks attach to the family, not the preset.
- **Most vision models are already at their native 262k.** A text-only twin gains context only where VRAM, not the
  model, sets the limit: `gemma4-31b` (65k until S4 measured 262k with images) and ninfer's one-GPU Inkling (256K). `qwen3.8-27b-single`'s 262k is
  plans/context-and-quality-benches.md A1; this plan does not redo it.
- **The tray compiles with the Windows C# 5 compiler**: no string interpolation, no `?.`, no expression-bodied
  members (install-tray.ps1).
- **Do not load models, start Strata or stop the router to test S1-S3.** The page only reads files and the tray's
  own state. S4's loads happen in a bench session Paul starts, with `nvidia-smi` idle first.

### ~~S1 — The catalog, the page and the tray item, on this PC~~ · Opus 5.5 / medium — SHIPPED 2026-11-27 {#s1}

Shipped: the tray serves the page on `127.0.0.1:8407` from `model-catalog.ps1` + `model-catalog.json`; `status.json` is the front door's engine status. Body and rulings: [model-finder_SHIPPED.md](./model-finder_SHIPPED.md#s1).

### S2 — Reachable from the laptop · Sonnet 5.5 / medium {#s2}

**Status:** code and tests merged (PR #34); the last box is Paul's.
- **Note (from S1):** `RequestLoop.Prefixes(port, shared)` in `tray/RequestLoop.cs` already gives both prefix sets;
  `ModelFinder.Prefixes()` calls it with `false`. The finder is started by `StartModelFinder()` in
  `tray/TrayModelFinder.cs`; put `BindListener` beside it in `RequestLoop.cs` and test it from `ModelFinderTests.cs`.
**Touches:** `tray/RequestLoop.cs`, `tray/ModelFinder.cs`, `tray/TrayModelFinder.cs`, `tray/TraySwitchboard.cs`,
`tray/LlamaTray.cs` (the Share toggle), `allow-switchboard.ps1` → `allow-tray-ports.ps1`, README.md, AGENTS.md.
**After:** S1.
**Seam:** the listener's prefixes for `shareOnNetwork` true and false, and the allow script.

The bind-with-fallback in `ApplySwitchboard` becomes `static string BindListener(Action<string[]> start,
Func<bool, string[]> prefixes, bool shared, string what, Action<string, ToolTipIcon> notify)` returning
`"network"`, `"local"` or null, used by both listeners; the Share toggle re-applies both. With Share on network the
page binds `http://+:8407/`, falling back to loopback with a notice like the front door. It stays read-only and
needs no token: it shows nothing a router client could not list. `allow-tray-ports.ps1` reserves 8407 and 8409 and
adds one firewall rule per port with the front door's scope (192.168.1.0/24, 100.64.0.0/10).

- [x] Red test: the prefixes for both settings (and `BindListener`'s fallback, in `ModelFinderTests.cs`).
- [x] Every reference to `allow-switchboard.ps1` now names the new script (`git grep` empty).
- [x] Paul runs the script once as admin, then opens `http://<PC>:8407/` from the laptop (his laptop and an admin
      prompt; nothing here reaches either).

### ~~S3 — Benchmark scores, sortable, each explained~~ · Opus 5.5 / high — SHIPPED 2026-11-27 {#s3}

Shipped: eleven benchmark columns from ten publishers' pages (57 scores in `model-catalog.json`), each sortable with its explanation; the page opens sorted by GPQA Diamond. Body and rulings: [model-finder_SHIPPED.md](./model-finder_SHIPPED.md#s3).

### ~~S4 — Text-only presets where dropping the picture reader buys context~~ · Opus 5.5 / medium — SHIPPED 2026-11-30 {#s4}

**Status:** shipped; numbers in README.md § Inkling 2 Mini, text only on GPU 1.
- **Ruling:** Gemma needs no twin and no CPU picture reader: with `mmproj` on GPU both lanes hold 262,144 (peak
  19.3 / 22.5 GiB on the `-mtp` lane), so the presets were raised in place and `no-mmproj-offload` was never tried.
  The 65k was an estimate, never a measured ceiling.
- **Ruling:** Inkling's text-only arm is a fourth profile, `inkling2-mini-text` at 288K (304K is 19 MiB short), not a
  replacement: it reads prompts ~13% slower (512-token chunks; estimate, one run each), and the 256K profile keeps images. It is marked
  `Vision = $false` in the `$Inkling` table, which `model-sources.ps1` now reads instead of assuming images.
- **Ruling:** Hermes (`%LOCALAPPDATA%\hermes\config.yaml`) got the new id and Gemma's context too, though the slice
  named only Pi, VS Code and opencode; VS Code and Hermes list only `gemma4-31b-mtp` of the two Gemma lanes, as before.
- **Note (from S3):** a text-only twin belongs to its model's `family` in `model-catalog.json`, so it shows that
  family's benchmark scores with no further edit.
**Touches:** `presets.ini`, `start-ninfer.ps1`, `model-catalog.json`, Pi's `models.json`, VS Code's
`chatLanguageModels.json`, `sync-opencode.ps1` run, README.md; both GPUs.
**After:** S1.
**Seam:** the router's `/models` and a needle prompt at the new context.

Candidates: `gemma4-31b` / `gemma4-31b-mtp` (65k with images) and ninfer's `inkling2-mini` on GPU 1 (256K). For
the Gemma first try keeping images with the picture reader on the CPU (`no-mmproj-offload`, if `llama-server
--help` on b10951 lists it): one preset, both uses. A twin is added only if that arm misses the context or takes
over 3 s per picture. Inkling's text-only arm drops `--vision`. Only files already on disk; nothing is downloaded.

- [x] Each arm: peak `nvidia-smi` under 23.5 GiB on both cards, no `retrying without pipeline`, a needle found
      near the new context, tool calls pass.
- [x] No download: every model path in the diff already exists on disk.
- [x] Each adopted preset or twin is in Pi, VS Code, opencode and the page.
