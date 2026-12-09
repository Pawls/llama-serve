# Shipped slices of [qwen4-35b-a3b.md](./qwen4-35b-a3b.md)

## Q1 — Qwen4 on Strata, Qwen3.6 removed, Inkling decided {#q1}

**Status:** done 2026-12-05. Every check passes; Inkling decided and carried out 2026-12-05 (below).
**Touches:** Strata install (outside the repo), `tray/LlamaTray.cs`, `stop-strata.ps1`, `model-catalog.json`,
`presets.ini`, `README.md`, `AGENTS.md`, client configs.
**After:** none
**Seam:** `start-strata.ps1 -Model <size>` and the server on :8411; `test-model-finder.ps1` for the catalog.

- [x] Strata code on 0.2.27, existing configs unchanged, Qwen4 engine (`strata-q4-lite` 0.1.74) installed.
- [x] UD-Q8_K_XL installed as a custom build at 1M context, both GPUs, pictures and the draft layer on.
- [x] Starts without a `LOW` line: 2,568 / 1,400 MiB of VRAM free, all 10,240 experts in VRAM, ~18 GB of RAM free.
- [x] Tool calls 3/3.
- [x] Reads a simple test picture (large text, two shapes), through the CPU picture reader.
- [x] **Reads a real screenshot** (1920x1080, 15 px text, 24 codes): 0-1 at setup's limit of 300 picture tokens, 22 at
      1024, 22-23 at 2048 on both builds; both configs say 2048. The Q8 build reads on the GPU (`"gpu": true`: 4.6 s
      for the first picture instead of 41 s, 1,484 MiB still free); the single card stays on the CPU (38 s).
- [x] Single card: UD-Q4_K_XL on GPU 1 (`strata-qwen4-35b-a3b-ud-q4_k_xl`, 1M context) loads with 590 MiB of VRAM free,
      8,296 of 10,240 experts on the card, 17.5 GB of RAM free; tool calls 3/3; net tok/s code 192 / 176 / 166, essay
      159 / 147 / 139 (`logs\bench-depth-20261205-0121.txt`); needle found at 798,299 tokens (499 s).
- [x] Code for it: `start-strata.ps1` and the tray let a GPU 1 model run while GPU 0 is reserved, and tell two sizes with
      one model id apart (both Qwen4 builds share `qwen4-35b-a3b-ud-q4_k_xl`). Compiles; `test-switchboard.ps1` 97/97.
- [x] Needle found at 377,083 tokens (96 s) and 798,299 tokens (261 s); peak VRAM 23,472 / 21,010 MiB.
- [x] Needle found at 1,031,496 tokens (388 s). Net tok/s at 2K / 52K / 128K, medians of 5: code 179 / 168 / 154,
      essay 148 / 136 / 128 (`logs\bench-depth-20261204-1814.txt`); peak VRAM 23,742 / 21,010 MiB.
- [x] `stop-strata.ps1` stops the new engine and frees both cards.
- [x] Tray rebuilt with `install-tray.ps1` (2026-12-05); with the single-card build loaded, a router load made the tray
      unload Strata within ~12 s. The menu click itself was not driven.
- [x] Catalog row added (`test-model-finder.ps1` passes).
- [x] Pi, VS Code, Hermes and opencode list Qwen4 (one entry, "Qwen4 35B-A3B 1M") and no longer list Qwen3.6.
- [x] Qwen3.6 presets, catalog rows and README table rows removed (on the branch; the router was not restarted).
- [x] Qwen3.6 model files deleted (`F:\AI\models\llm\unsloth\Qwen3.6-35B-A3B-GGUF` gone, checked 2026-12-05).
- [x] Inkling carried out per the Note (2026-12-05): 141 GB freed (F: 132 -> 273 GB free). Swift is the first
      `$Inkling` row and the tray's first Inkling item; the deleted profiles and the Strata size are gone from the
      tray, `model-catalog.json`, Pi, VS Code, Hermes and opencode (`sync-opencode.ps1`: 2 ninfer models). The tray
      finder on :8407 lists only `inkling2-mini-swift` and `inkling2-mini-q8`. `stop-strata.ps1` and the tray no
      longer match `strata-inkling`. New check: every `.ninfer` file `start-ninfer.ps1` names is on disk.
      `test-model-finder.ps1` and `test-switchboard.ps1` (97/97) pass; tray rebuilt. A2/A3 repointed to Swift; A5
      struck there; `plans/strata-inkling.md` archived.
- [x] README.md and AGENTS.md updated.

**Note (2026-12-04, updated 2026-12-05):**

- **GPU checks done 2026-12-05** with `logs\single_card_checks.sh`, `logs\q8_screenshot.sh` and `logs\q4_handover.sh`;
  results are in the boxes above and README.md § Qwen4-35B-A3B on Strata. The Q8 build on GPU 1 alone also ran on
  2026-12-04: code 56, essay 80 tok/s, 4-6 GB of RAM free (2 runs; its config is deleted; not in the README).
- **ninfer-all 2026-12-05.1 runs Qwen4-35B-A3B** (unpacked in `F:\AI\ninfer-3090`, not in use). Its n-gram tables are
  Strata's shard 2 files byte for byte, so only the `.ninfer` model needs downloading. Whether to try it is hitl task #54.
- **The model id says Q4, the weights are Q8.** `model_name` in
  `F:\AI\strata\terminal\strata-qwen4-35b-a3b-custom-ud-q8-k-xl.json` is `qwen4-35b-a3b-ud-q4_k_xl` on purpose:
  Strata 0.2.27 turns pictures and the draft layer off for a Qwen4 id it does not know (`build_of_model_name` in
  `strata_control\qwen4_family.py`). Display names in clients say UD-Q8_K_XL.
- **Set by hand in that config** (setup wrote a one-GPU config): `gpu` [0, 1], `layer_split` auto, `sampling`,
  `before_load`, `idle_unload_s`, `reasoning_effort`, and in `args` `--vram-reserve-mib 1344`,
  `--vram-reserve-later-mib 1728`, `--conversation-cache-mib 0`, `--resident-experts`. The engine's "past the trained context of 262144" warning is wrong for this model (the GGUF says
  1,048,576), so no rope scaling.
- **Disk to free:** `F:\AI\Strata-data\models\qwen4-35b-a3b\Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf` (25 GB)
  was only needed for the conversion. F: has 60 GB free.
- **Qwen3.6 files:** `F:\AI\models\llm\unsloth\Qwen3.6-35B-A3B-GGUF` (42 GB). Searches of `F:\AI` configs and LM Studio
  found no other user of it; the stopped WSL distro was not searched. The HauhauCS Qwen3.6 fine-tune is a separate
  model and stays.
- **Inkling decided (Paul, 2026-12-05, in chat):** keep two ninfer profiles, delete everything else Inkling, no
  rollback copies anywhere.
  - **Keep:** `inkling2-mini-swift` (GPU 1, 256K, images; `models\swift-inkling2-iq4xs`, 16 GB) and `inkling2-mini-q8`
    (both GPUs, 512K, UD-Q8_K_XL; `models\inkling2-q8kxl-20261124`, 23 GB), the ninfer-all build they run
    (`$InklingBuild`, `...-1df7897c45a6`), their `.pfx` caches, and `ninfer-rtx3090-...-0.18.0-rtx3090` (Qwen3.8-27B).
  - **Delete:** profiles `inkling2-mini`, `inkling2-mini-text`, `inkling2-mini-2gpu`, their weights
    `models\inkling2-iq4xs-20261124` and caches `cache\inkling2-mini.pfx`, `cache\inkling2-mini-2gpu.pfx`; the 2026-11-21
    rollbacks `models\inkling2-iq4xs`, `models\inkling2-q8kxl`; Strata Inkling SQ-20 entirely (both
    `strata-inkling-2-mini-sq-20*.json`, their `run-*.bat`, logs and `.bak`, `F:\AI\Strata-data\models\inkling-2-mini`,
    `packs\inkling-2-mini-sq-20`; leave the Inkling engine component under `%LOCALAPPDATA%\Strata` alone);
    `F:\AI\models\llm\unsloth\Inkling-2-Mini-GGUF`; every `ninfer-windows-*` build folder but `$InklingBuild`. About 142 GB.
  - **Ruling (2026-12-05):** "every build folder but `$InklingBuild`" took the unused `2026-12-05.1` (the Qwen4
    candidate) too; its archive stays in `F:\AI\ninfer-3090\_download\2026-12-05.1`, so a trial unpacks it again. The
    `_download` archives of the deleted older builds (`2026-11-25.3`, `2026-12-01.4`) went as rollback copies.
  - **Ruling (2026-12-05):** Hermes has no ninfer provider (none in `~\.hermes\config.yaml`), so only its Strata
    entry changed; README and AGENTS.md no longer claim `hermes --provider ninfer`.
  - **Then:** Swift becomes the default ninfer profile (first row of the `$Inkling` table); remove the deleted profiles
    and the Strata size from the tray (`NinferModels`, `StrataSizes`), `model-catalog.json`, Pi, VS Code, Hermes and
    opencode (`sync-opencode.ps1`); README and AGENTS.md; repoint A2 and A3 of `plans/context-and-quality-benches.md`
    to Swift Inkling; archive `plans/strata-inkling.md`. Stop ninfer and Strata first if they run (`stop-ninfer.ps1`
    saves caches). `feat/finder-manage` moves the `$Inkling` table into `ninfer-profiles.json`; it needs the same rows
    removed when it merges after this.
- **Inkling decision (background).** Paul's condition is met on two GPUs (1.03M against 768K), and the single-card Qwen4 is what
  replaces Inkling's GPU 1 profile once it passes its checks. Swift Inkling 2 Mini was added only on 2026-12-03, and
  `plans/context-and-quality-benches.md` (A2, A3) still uses Inkling. Tell Paul before deleting
  `F:\AI\ninfer-3090\models\*inkling*` and `F:\AI\Strata-data\models\inkling-2-mini`.
- **Video:** Strata takes no video. ninfer-all does, unchecked on Qwen4 by its author; trying it needs its 2026-12-04.4
  build and ~31 GB of model files.
- **Unrelated, found on the way:** `strata-unsloth-ud-q4_k_xl.json` has `--prefill auto`; AGENTS.md says it must be
  put back to 2048 after every update. It was already `auto` before today's.
- `bench-needle.py` is committed here, so A1 in `plans/context-and-quality-benches.md` no longer has to add it.
