# AGENTS.md

Read this first. It covers what this repo is, how the pieces fit, what to check before touching anything, and where
everything lives. [README.md](./README.md) is the user-facing manual and the record of every measurement (model tables,
dated bench results, per-engine-version notes); this file does not repeat them. Keep this file to orientation, rules
and traps: a dated measurement or an install story belongs in README.md.

## What this repo is

`llama-serve` is the control layer for running local LLMs on Paul's PC and handing them to coding agents. It holds
configs, launch scripts and a tray app. It does not contain any inference engine or model. Three engines sit behind it:

| | The router | Strata | ninfer-all |
|---|---|---|---|
| What | llama.cpp's `llama-server` in router mode, serving [presets.ini](./presets.ini) | A separate engine for Qwen3.8-Flash-Next (125B MoE) and variants, Swift 1.5, Unsloth 4-bit, and Qwen4-35B-A3B | iamwavecut/ninfer-all (the ninfer-3090 line): Swift Inkling 2 Mini |
| Port | `http://127.0.0.1:8410` | `http://127.0.0.1:8411` | `http://127.0.0.1:8412` |
| Where | `F:\AI\llama.cpp\b13494\llama-server.exe` (`$Build` in [start-router.ps1](./start-router.ps1)) | `F:\AI\strata` (code), `F:\AI\Strata-data` (`models\`, `packs\`, `mtp\`, `dflash2\`) | `F:\AI\ninfer-3090\<build>` (`$InklingBuild` in [start-ninfer.ps1](./start-ninfer.ps1)), `.ninfer` weights in its `models\` |
| Loading | On demand, one model at a time (`--models-max 1`), 15-60 s | One model, ~30-60 s, ~40 GB RAM pinned | 8-15 s |
| Autostart | Yes, through the tray | No, on purpose (below) | No |

**Strata is not this repo and not llama.cpp.** `F:\AI\strata` is a clone of `Niko1221/Strata` (not a fork, no local
commits) with the user's generated configs in it. Since code 0.2.20 the configs (`strata-*.json`, `run-*.bat`), engine
logs, `engine\`, `.venv`, `setup.py`, `strata.py` and `serve\` live in `F:\AI\strata\terminal`; `UPDATE.bat`,
`START-HERE.bat` and `docs\` stay at the root, and the `run-*.bat` still `cd` to the root. Never commit there, and do not
edit its source. This repo only launches it ([start-strata.ps1](./start-strata.ps1),
[stop-strata.ps1](./stop-strata.ps1)) and coordinates GPU use. Strata's own agent docs: `F:\AI\strata\AGENTS.md`,
`docs\TROUBLESHOOTING.md`, `docs\DETAILS.md` (every setting), `docs\MULTI_GPU.md`, `docs\AI_SETUP.md`.

Clients that consume these servers (none of their configs are in this repo):

- **Pi**: finds the router through the user environment variable `LLAMA_BASE_URL=http://127.0.0.1:8410/v1`, using Pi's
  built-in `llama.cpp` provider (not the `huggingface/pi-llama` package, which resets model overrides after the first
  request). Effort for the Qwen3.8 presets comes from `modelOverrides` under `llama.cpp` in
  `~\.pi\agent\models.json`, which also pins `reasoning` for every preset; a new preset needs an entry there. Strata is
  the `strata` provider in that file, ninfer the `ninfer` provider (port 8412). The file holds an API key field; do not
  print it. `extensions` in `~\.pi\agent\settings.json` loads [clients/pi/strata-context.ts](./clients/pi/strata-context.ts)
  from this repo: it sets the active Strata model's context window from `/health`, so the shared Qwen4 entry keeps 1M
  in `models.json`. `sync-clients.ps1` keeps a ninfer entry's `contextWindow` there at the saved context.
- **Hermes**: `hermes --provider llama-router` (effort via `/reasoning low|medium|xhigh`; other values are an HTTP 500
  unless the `pawl-patches` plugin clamps them) and `hermes --provider strata`. No ninfer provider: it reaches
  Swift Inkling through its front-door provider (`llama-serve`, :8409).
- **VS Code chat**: `%APPDATA%\Code\User\chatLanguageModels.json`, generated from `presets.ini`; a new preset needs an
  entry. The **Strata** and **ninfer** groups were added by hand; one number per entry,
  `maxInputTokens`, is kept by script: [sync-strata-size.ps1](./sync-strata-size.ps1) sets the started Strata size's,
  [sync-clients.ps1](./sync-clients.ps1) a router preset's or ninfer profile's when its settings are saved in the tray or finder.
- **opencode**: `~\.config\opencode\opencode.jsonc` has no model discovery, so [sync-opencode.ps1](./sync-opencode.ps1)
  regenerates its three providers (router, Strata, ninfer) from `presets.ini`, `F:\AI\strata\terminal\strata-*.json` and
  `ninfer-profiles.json`. Rerun it after changing any of them; opencode reloads the file by itself. It turns opencode's
  background compaction off per model (a 1 s cache ttl) for every one-slot model but ninfer's, which accept only a 30m ttl.
- **agentmemory** (opencode's cross-session memory, :3111): global npm install of `@agentmemory/agentmemory` (0.9.35),
  started at sign-in by the scheduled task `agentmemory`; no LLM provider, so it makes no model calls. **MCP only since
  2026-12-08:** opencode reaches it through the `agentmemory` entry under `mcp` in `opencode.jsonc` (tools
  `memory_recall`, `memory_save`, and the `/recall` and `/remember` commands), so it no longer captures sessions on its
  own; when to look and save is in `~\.config\opencode\AGENTS.md` § Memory. With no LLM provider, only the hourly
  heuristic auto-forget runs; LLM consolidation is off (no background model calls). Its opencode plugin (`plugin\opencode\agentmemory-capture.ts` in the package) was removed because it changes the
  system prompt between requests (first request only, after attached files, and whenever stored memory changes), so the
  local servers re-read the whole conversation (upstream issue #720); it has no setting to stop that. Any memory plugin
  that adds text to the system prompt does the same; tool results land at the end and keep the cache.
  **Do not patch it or any third-party code without asking Paul first.**
- llama.cpp's own chat page at `http://127.0.0.1:8410/`.

## The machine

- 2x RTX 3090 (24 GB each), no NVLink (Paul declined it; do not suggest it), Intel i5-12600K, 64 GB RAM, Windows 11.
- **GPU 0 (`01:00.0`, Suprim X, PCIe x16) drives the Windows desktop.** Budget it at ~19-21.5 GiB usable. **GPU 1
  (`04:00.0`, Founders Edition, headless) is PCIe Gen4 x4.** Layer split is fine over x4; never use `-sm row`.
- **Both cards are undervolted in MSI Afterburner** (always in the tray): flat from 850 mV at 1680 MHz (GPU 0) and
  1650 MHz (GPU 1), power limit 100%. `nvidia-smi` shows only the stock power limits, not the curve. The scheduled task
  `Afterburner_Reapply_Undervolt_On_TDR` re-applies Profile 1 after a driver reset. **Installing a driver drops the
  undervolt and does not fire that task**: re-apply Profile 1 by hand, then check that GPU 1 holds 1650 MHz under load.
  State the undervolt with any published benchmark.
- `CUDA_DEVICE_ORDER=PCI_BUS_ID` is set in `start-router.ps1`; without it two identical cards tie and `tensor-split`
  can land reversed.
- **WDDM moves VRAM into system RAM instead of failing when two programs share a card**, and the model runs 5-10x
  slower. (Alone on a card, CUDA refuses: out of memory.) The tray checks every finished load and unloads a model that was
  moved ([tray/GpuFit.cs](./tray/GpuFit.cs); README § Changing a model's settings has the counters and measurements).
  Without the tray, check by hand after a load; free VRAM alone does not show it.
- **Other programs share these GPUs and nothing coordinates them:** ComfyUI (`F:\AI\ComfyUI_windows_portable_cu128_v092`),
  the club-3090 vLLM/llama.cpp stack in WSL (ports 8020-8213), LM Studio, Unsloth Studio, games. Before any benchmark
  or load test, run `nvidia-smi` and confirm the GPUs are idle.
- Ports: 8080 is taken by signal-cli in WSL, which is why the router is on 8410.
- Models live in `F:\AI\models\llm\<publisher>\<repo>\`. Unsloth Studio downloads land in `F:\AI\models\llm\hub` and
  are hardlinked in by [link-hub-models.ps1](./link-hub-models.ps1). That folder also holds `HANDOFF.md` (the rig and
  why each llama.cpp flag is set; read §1-2 before changing a preset), `MODEL_REFERENCE.md`, `OWNED_MODELS.md`,
  `CODING_BENCHMARK.md`, `FILE_TREE.md`.
- **Paul keeps no rollbacks** (old engine builds, old model files, archives of installed builds): delete what an
  update replaces once the new one is checked. Exception: Strata's own `engine\.previous`, which setup manages.

## How the pieces fit

```text
Windows logon task "llama-router"
  -> tray\bin\LlamaTray.exe (single instance, polls every 2 s)
       -> start-router.ps1 -> llama-server router :8410 -> child llama-server per model (presets.ini)
       -> start-strata.ps1 -> F:\AI\strata\terminal\run-<size>.bat -> Strata server :8411 (user starts it by hand)
       -> start-ninfer.ps1 -> ninfer-serve :8412, GPU 1 or both (user starts it)
                             (-Model <profile of ninfer-profiles.json>)
```

**Only one engine may hold the GPUs at a time.** For ninfer the scripts enforce it: `start-ninfer.ps1` stops Strata and
the router (any client request would load a two-GPU preset onto GPU 1), and `start-router.ps1` and `start-strata.ps1`
run `stop-ninfer.ps1` first. The tray starts the router again when ninfer stops, if the tray had stopped it for ninfer.
Between the router and Strata, two hooks enforce it:

- Strata to router: `before_load` in `F:\AI\strata\terminal\strata-<size>.json` runs
  [unload-router-model.ps1](./unload-router-model.ps1) before Strata loads, and waits until the router child is gone.
  A failed hook still loads (503 only with `min_free_vram_mib` or `"before_load_strict": true`; neither is set), so if
  it fails Strata loads beside the router model and WDDM spills.
- Router to Strata: the router has no such hook. The **tray** notices a router model loading while Strata is loaded
  and unloads Strata. While Strata's engine is up but `/health` still says not loaded, the router model is unloaded
  instead (2026-11-16: a Pi prompt loaded a 27B model during a Strata reload, the commit limit ran out and the PC froze
  for minutes). Not covered: the vision encoder (`strata-vision.exe`), and the seconds while an engine exits. With the
  tray not running, nothing stops a router load beside Strata.

Other moving parts (usage is in README.md):

- **Idle unload.** Off: Paul wants no model unloaded unless the PC would otherwise crash (`StrataIdleMinutes` 0). [tray-settings.ps1](./tray-settings.ps1) reads `tray-settings.json` (`RouterIdleMinutes`,
  `StrataIdleMinutes`; untracked, a missing key means never). `write-router-presets.ps1` writes `logs\presets.run.ini`, a copy of
  `presets.ini` with `sleep-idle-seconds` added to `[*]` (the router's own flag does not reach its children).
  `start-strata.ps1` writes `idle_unload_s` into the Strata config JSON (keeping a `.bak`). Both apply at the next start.
- **Reserve GPU 0.** The tray toggle sets `ReserveGpu0`; `write-router-presets.ps1` then writes `logs\presets.run.ini` with only
  `[*]` and the presets whose `device` and `spec-draft-device` lines are all `CUDA1`. `start-strata.ps1` (except for a
  GPU 1 config such as single-card Qwen4) and the two-GPU ninfer profiles refuse to run, and the tray greys out their
  items. A new single-GPU preset needs `device = CUDA1`, plus entries in Pi's `models.json` and VS Code's
  `chatLanguageModels.json`. The only such presets are `muse-glimmer-1.5-q4` and `-q5`. Paul's rule: a lane goes only when a member of
  its own family bests it (README § The models).
- **Changed load settings.** The tray's and the finder's settings dialogs load a model with other settings, for one load
  or saved (README § Changing a model's settings). Built-in values stay in `presets.ini`, the Strata configs and
  `ninfer-profiles.json`; saved ones are in `load-settings.saved.json` (untracked) and win at every start, so **a model that does
  not run as its launch file says may have a saved setting: check there first** (bench scripts included).
  [load-settings.json](./load-settings.json) is the allowlist, checked by both `load-settings.ps1` and
  `tray/LoadSettings.cs`; never add a path, port, device or command to it (values arrive over the network and ninfer's
  reach `cmd /c`). The router always runs on `logs\presets.run.ini`, generated by
  [write-router-presets.ps1](./write-router-presets.ps1). Readers of launch files go through `model-sources.ps1`, which
  takes the saved file as an argument; without it they give the built-in values. Tests:
  `tray\tests\load-settings.tests.ps1`. Plan: [dev-notes/archive/load-settings.md](./dev-notes/archive/load-settings.md).
- **Share on network.** `ShareOnNetwork` makes `start-router.ps1` pass `--host 0.0.0.0`, so the router also answers on
  LAN and Tailscale IPv4 addresses. Who gets in is decided by the `llama-server` firewall rules (README § Using it from
  another machine). A remote request can load a model and so evict Strata.
- **Front door (switchboard), port 8409.** The tray toggle `SwitchboardEnabled` (off by default) starts a proxy in the
  tray ([tray/Switchboard.cs](./tray/Switchboard.cs), engine switching in
  [tray/TraySwitchboard.cs](./tray/TraySwitchboard.cs)). A request that names a model starts or swaps whatever engine
  serves it, waits until it answers, then proxies. **It is the one path that starts Strata, ninfer or a router model
  without Paul at the PC** and it takes the GPUs from whatever is running, so only the token holder
  (`logs\switchboard-token`, Bearer or `x-api-key`, no loopback exemption) may use it. `POST /switchboard/free` unloads
  everything. With `ShareOnNetwork` it needs [allow-tray-ports.ps1](./allow-tray-ports.ps1) once, as admin (else it
  falls back to loopback with a notice). Tests: `.\test-switchboard.ps1` (fake engines, no GPUs). Log:
  `logs\switchboard.log`. One line per forwarded request goes to `logs\switchboard-usage.jsonl` (client, agent, model,
  engine, status, timings, tokens; never prompt or reply text, or the token). Usage and fields: README § Using the front
  door; `.\usage-report.ps1` sums the file. Plans: [dev-notes/archive/switchboard.md](./dev-notes/archive/switchboard.md),
  [dev-notes/archive/front-door-usage-log.md](./dev-notes/archive/front-door-usage-log.md).
- **Model finder, port 8407.** A read-only page the tray serves ([tray/ModelFinder.cs](./tray/ModelFinder.cs),
  [tray/TrayModelFinder.cs](./tray/TrayModelFinder.cs), `web\`) listing every router preset, Strata size and ninfer
  profile. Its Load and Delete buttons run in the browser against the front door (token kept in `localStorage`).
  [model-catalog.ps1](./model-catalog.ps1) builds `logs\model-catalog.json` from the launch files through
  [model-sources.ps1](./model-sources.ps1) (which `sync-opencode.ps1` also uses) plus
  [model-catalog.json](./model-catalog.json) (descriptions, speeds, benchmark scores in `families`);
  [model-files.ps1](./model-files.ps1) sizes each entry (hardlinks counted once);
  [remove-model.ps1](./remove-model.ps1) deletes a model everywhere it is configured (README § Using the model finder).
  **A new preset, Strata size or ninfer profile needs a row in `model-catalog.json`**; `.\test-model-finder.ps1` fails
  until it has one. An uncensored or abliterated model's row also needs `"noRefusals": true` (the finder and the
  tray menu tag it; the same test checks file names). The catalog's `unused` list is files and folders no entry uses, by file id; **a file an engine
  loads without a config naming it is in use only if `model-sources.ps1` says so** (`$StrataCompanions`: Inkling's
  `dflash2.safetensors`, tokenizer and config beside a `--native` file), so a new such companion needs adding there or
  the list offers it for deletion. Plans: [dev-notes/archive/model-finder.md](./dev-notes/archive/model-finder.md),
  [dev-notes/archive/model-finder-manage.md](./dev-notes/archive/model-finder-manage.md).
- **Memory saver.** [memory-saver.ps1](./memory-saver.ps1) closes and reopens background apps to free RAM for Strata
  (matters mainly for UD-Q4_K_XL, ~4 GB free otherwise). Ticks live in `memory-saver.choices.json` (untracked); what it
  closed is in `logs\memory-saver.json`.
- **The tray** is the C# files in `tray\` ([tray/LlamaTray.cs](./tray/LlamaTray.cs) menu and engine state,
  [tray/EngineClients.cs](./tray/EngineClients.cs) status queries, `Switchboard.cs`, `TraySwitchboard.cs`,
  `ModelFinder.cs`, `TrayModelFinder.cs`, `LoadSettings.cs`, `TrayLoadSettings.cs`, `LoadSettingsDialog.cs`, `GpuFit.cs`,
  [tray/RequestLoop.cs](./tray/RequestLoop.cs) the shared listener), compiled
  with the C# compiler built into Windows (no SDK) by [install-tray.ps1](./install-tray.ps1) into `tray\bin\`
  (untracked). `tray\tests` is built only by `test-switchboard.ps1` and `test-model-finder.ps1`. After editing the tray,
  re-run `install-tray.ps1`; that restarts the user's tray, so say so.

## Strata

- **Sizes installed:** Swift 1.5 IQ3_S (default; model id `swift-1.5-iq3_s`), Qwen3.8-Flash-Next IQ3_XXS, the same
  with room left on GPU 0 (`iq3_xxs-gpu0room`, sharing IQ3_XXS's files and model id, so the front door names the two
  `strata/<size>` as it does Qwen4's), Unsloth UD-Q4_K_XL, and seven Qwen4-35B-A3B configs (below). Configs are `F:\AI\strata\terminal\strata-<size>.json`; the tray's
  Strata submenu has one item per size (`StrataSizes` in `LlamaTray.cs`, default first) and passes `-Model` to
  [start-strata.ps1](./start-strata.ps1) (default `swift-iq3_s`). Each client lists every id. Strata answers with
  whichever size is loaded, except that **since upstream's 2026-11-23 `check_model` (`terminal\serve\server.py`) a request naming
  another Strata-shaped id** (`qwen3.8-flash-next-*`, a bare size name such as `iq3_xxs`) **gets 404
  `model_not_found`**; `swift-1.5-iq3_s`, the Qwen4 id and non-Strata names still reach the loaded size. **Qwen4's
  seven sizes share one id**, so on :8411 no client can pick between them; opencode's front-door provider lists them as
  `strata/<size>` ([sync-opencode.ps1](./sync-opencode.ps1), `SwitchTarget.Add` in [tray/Switchboard.cs](./tray/Switchboard.cs)).
  The shared entries follow the running size's context (1M, or 262K or 384K on the 3-slot sizes): `start-strata.ps1` runs
  [sync-strata-size.ps1](./sync-strata-size.ps1), which records the size in `logs\strata-size` and rewrites opencode's
  and VS Code's entry, and Pi's extension reads `/health` (README § Using the front door, "Equal ids"). A Strata start
  therefore writes two client files; a hand launch of `run-<size>.bat` skips it.
- **Do not start Strata, load a router model, or stop the router unprompted**: loading locks 17-36 GiB and can leave
  the PC unresponsive for up to a minute, and it takes the GPUs from whatever Paul is doing. (The front door does this
  on a remote request, by design; a session of yours must not call it to test.)
- **Hand-added config keys.** `setup.py` writes the config; these are ours and must survive an update (the 0.2.9+ setup
  keeps unknown keys and carries `args` into `user_args`; after any setup run, diff them):
  - every config: `before_load`, the top thinking level as `reasoning_effort` (Flash-Next sizes `"high"`: their
    config check refuses `xhigh`, and Strata sends `high` to the template as its top level, `xhigh`; Qwen4 sizes
    `"xhigh"` and `"effort": "xhigh"`, since Qwen4's `high` is one level below; `serve\qwen4_dialect.py`), and a
    `"sampling": {"temperature": 1.0, "top_p": 0.95, "top_k": 20, "min_p": 0.0}` block (without it a request that sends
    no temperature decodes greedy, and greedy loops on tool calls; a request's own fields win);
  - `--conversation-cache-mib 12288` with `--conversation-cache-min-free-mib 6144` on every one-slot size but Flash-Next
    UD-Q4_K_XL: an agent and its subagent take turns without re-reading their prompts, and a conversation alone pays nothing. That size
    (~4 GB RAM free) and the 3-slot sizes carry `0` (README § Conversation cache back on);
  - `--resident-experts` on IQ3_XXS and Swift (leaves the GPU-cached experts out of the RAM copy: free RAM
    7.5 to 28 GB, same decode; Swift needs it, a full copy would want ~78 GB);
  - **`--vram-reserve-mib` / `--vram-reserve-later-mib`**: setup's values are too small for the desktop card. After
    any engine, config or desktop-app change, read `VRAM free with everything loaded` in the start log
    (`F:\AI\strata\terminal\strata-<size>.log`); a "LOW" means raise `--vram-reserve-later-mib` to the value the log
    asks for. Swift's is 3092, IQ3_XXS's 1310, UD-Q4_K_XL's 1728, all with `--vram-reserve-mib 1344`. **Under
    `"layer_split": "auto"` the launcher orders the cards `1,0`, so `--vram-reserve-mib` is GPU 1's reserve and
    `--vram-reserve-later-mib` the desktop card's**; `nvidia-smi` after a load shows which card a change freed;
  - `iq3_xxs-gpu0room`: `--vram-reserve-later-mib 7040` and `"env": {"STRATA_VRAM_FREE": "device"}`, which leave about
    4.5 GB of GPU 0 free for another program (README § Flash-Next IQ3_XXS with room on GPU 0); otherwise the IQ3_XXS
    config, so a change to one goes into both;
  - Swift: `--adapt-async 1`, `"env": {"STRATA_PF_FUSED": "1"}` (without it Windows may refuse to pin the RAM copy and
    prompts read at a third to half the speed; check the log for `page-locking refused`), `--prompt-cache-spread`,
    `"expert_profile_save": "expert-profile-swift-learned.bin"` (saved on unload and every 10 min; `stop-strata.ps1`
    unloads first so a stop saves it; to go back stop Strata, remove the key, delete the file);
  - UD-Q4_K_XL: `--adapt-async 1` and `--prefill 2048`. **Every `setup.py --update` rewrites `--prefill 2048` to
    `auto`**; put it back. Free RAM is ~4 GB at load and 1-1.5 GB during a bench, so run it with the memory saver.
  - every Qwen4 config: `"drafting": "dflash2"` (setup writes `"off"`, which with the configs' `--spec 2` means MTP).
    DFlash2 reads `F:\AI\Strata-data\dflash2\qwen4-35b-a3b-dflash2.q4_0-selq4.pack`; without it a start falls back to
    MTP (`Drafting: MTP (the DFlash2 drafter isn't downloaded yet)`) and `strata.py drafting fetch --config
    strata-<size>.json` fetches it again (README § DFlash2 drafting and engine 0.1.79).
- **DeepSeek-V4.1-Flash** is installed on trial, size `deepseek-v4.1-flash-gsq-rco-iq1_s` (engine component
  `dsv41`), not in the tray, Pi or VS Code (opencode lists it); it reads experts from SSD
  (README § DeepSeek-V4.1-Flash on Strata).
- **Unsloth Dynamic 3.5 (Qwen4):** Q4_K_XL is on it, Q8_K_XL is not: Strata cannot load its BF16 head (README
  § Unsloth Dynamic 3.5 files). Check that before swapping a newer Q8 file in.
- **Qwen4-35B-A3B** (README § Qwen4-35B-A3B on Strata): `strata-qwen4-35b-a3b-custom-ud-q8-k-xl.json` (both GPUs, 1M,
  picture reader on the GPU) and `strata-qwen4-35b-a3b-ud-q4_k_xl.json` (GPU 1 alone, 1M, picture reader on the CPU,
  allowed while GPU 0 is reserved). `strata-qwen4-35b-a3b-q8-par3.json` is the Q8 weights with `--batch 3`: three
  conversations at 262K, both GPUs, picture reader pinned to GPU 1 (README § Qwen4 with three slots);
  `strata-qwen4-35b-a3b-swift-q8-par3.json` is the same on the Swift Q8_K_XL files.
  `strata-qwen4-35b-a3b-q6-par3.json` is the 3-slot size that leaves about 4 GB of GPU 0 free: UD-Q6_K_XL weights,
  three conversations at 384K (README § Qwen4 Q6_K_XL with 3 slots and room on GPU 0); its folder `qwen4-ud-q6_k_xl`
  hardlinks the Q8 folder's PLE shard, `mmproj-BF16.gguf` and `mtp-rt`.
  `strata-qwen4-35b-a3b-custom-swift-q8-k-xl.json` is ukisai's Swift fine-tune at Q8_K_XL, set up like the Q8 config
  (README § Swift Qwen4 Q8_K_XL); its folder `swift-qwen4-q8_k_xl` hardlinks the Q8 folder's PLE shard (byte-identical),
  `mmproj-BF16.gguf` and `mtp-rt`. `strata-qwen4-35b-a3b-custom-abliterated-q8-k-xl.json` is SC117's abliterated
  UD-Q8_K_XL, the same arrangement in `abliterated-qwen4-q8_k_xl` (README § Abliterated Qwen4 Q8_K_XL).
  **All use the model id `qwen4-35b-a3b-ud-q4_k_xl` on purpose**: Strata 0.2.27
  turns pictures and the draft layer off for a Qwen4 id it does not know, so the tray tells them apart by the size
  it started. All set `vision.max_tokens` 2048 (setup's 300 cannot read a 1080p screenshot). Its engine is a separate
  component, `%LOCALAPPDATA%\Strata\components\shapes\q4_lite\engine\<version>\`; every config names that version
  folder in `vision.exe`, so a new engine needs the path changed. Update it with `shape_engine.ensure("q4_lite",
  <feed>)` (the same call setup makes; it test-starts, so the GPUs must be free). **Any `setup.py --family
  qwen4-35b-a3b` run does that too**, even with `--gguf-dir` and `--no-start`. The MTP draft layer (`mtp-rt` beside
  each build's weights, used only with `"drafting": "off"`) is our own build from Qwen's 2026-12-07 MTP weights, the
  revision setup pins since 0.2.29 (README § The 2026-12-07 drafter). The 25 GB
  `Qwen4-35B-A3B-UD-Q4_K_XL-00001-of-00002.gguf` in `F:\AI\Strata-data\models\qwen4-35b-a3b\` is used by none of the configs,
  but setup lists it as part of the install, so deleting it may make an update download it again (unchecked).
- **Versions.** Installed engine: `"version"` in `F:\AI\strata\terminal\engine\BUILD.json` (main and Qwen4 engines
  0.1.94 since 2026-12-29, Inkling engine 0.1.73); the `session is up (engine X)` log line shows the engine that last
  ran. Swift reads prompts slower on 0.1.94 and logs `page-locking refused` (README § Strata 0.2.44). The code tracks
  main (`UPDATE.bat` pulls it; v0.2.44 since 2026-12-29), so
  compare `git -C F:\AI\strata describe --tags` with `origin/main` after a fetch, not only with
  `gh api repos/Niko1221/Strata/releases/latest --jq .tag_name`. No config uses the Inkling
  engine component any more; it stays installed, and `--family inkling-2-mini` in setup would recreate a config.
  Per-version benches and install notes: README § Engine 0.1.x sections.
- **To update:** Strata must not be running. Record a baseline first ([bench-depth.ps1](./bench-depth.ps1)), then
  `cd F:\AI\strata; cmd /c ".\UPDATE.bat < nul"`: `git pull --ff-only` then `setup.py --update` (Python packages,
  config upgrades; **since 0.2.10 it no longer brings a newer engine**, only one older than setup's `MIN_ENGINE`).
  Back up `terminal\strata-*.json` and `run-*.bat` first; configs have stayed byte-identical so far. To install the
  feed's newest engine the way setup does (test start, old one kept in `engine\.previous`), run with
  `F:\AI\strata\terminal\.venv\Scripts\python.exe`:
  `import sys; sys.path.insert(0, r'F:\AI\strata\terminal'); import setup; from pathlib import Path;
  setup.engine_from_feed(Path(r'F:\AI\strata\terminal\engine'), updating=True)`. `strata.py update --check
  --no-control` shows what the feed offers. The engine's test start loads an installed model, so it needs the GPUs
  free. `python setup.py --rollback-engine` restores `engine\.previous`. Afterward: the VRAM LOW check above, tool calls
  (`.\test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`), and `strata-*.json` keys. If upstream rewrites its git
  history (happened 2026-10) and `git pull --ff-only` fails, with a clean clone and an empty
  `git diff HEAD <upstream commit with the same subject>`, `git reset <that commit>` (mixed) lets it fast-forward.
- **Restarts.** `stop-strata.ps1` returns only after the old launcher exited and unloads a loaded model before the
  kill (~5 s, up to ~15 s more while a reply runs); `start-strata.ps1` waits up to 30 s for a held `logs\strata.log`.
  No caller needs its own pause.
- **Sizing.** Per Strata's `docs\MODELS.md`: IQ3_XXS needs ~47 GB RAM+VRAM, IQ3_S ~55 GB, the Unsloth files 48 GB or
  more. The RAM KV cache costs ~13.7 KB per context token; a parked conversation takes more, ~2.5 GiB at 115k tokens and
  ~4.5 GiB at 250k on Flash-Next. Swift slows 20-30% when another program loads the CPU: check
  the CPU before a Swift bench.
- **Untried levers** (upstream figures, `F:\AI\strata\docs\DETAILS.md`; measured ones are in README):
  `STRATA_ROUTE_TAIL_SKIP=0` (quality), `--vision cpu` with a Q8_0 mmproj (frees ~1.4 GB VRAM, ~3 s a picture; Paul has
  not approved), `--draft-vocab en`, `STRATA_SPLIT_LEND_RESERVE=0`, `--prefill auto:N`, granting "Lock pages in
  memory" for large pages, and NVIDIA Control Panel's `CUDA - Sysmem Fallback Policy` = `Prefer No Sysmem Fallback` for
  `strata.exe` (turns a silent WDDM spill into an error).
- Inkling 2 Mini SQ-20 on Strata and Unsloth 3.1 UD-IQ3_XXS were tried and deleted (README § Inkling 2 Mini on Strata,
  § Swift 1.5 IQ3_S against Unsloth 3.1). A later `setup.py --family unsloth --model UD-IQ3_XXS` would recreate the
  latter with a `run-*.bat` on port 8080 (signal-cli's) and `--open`; change that to `--port 8411`.

## ninfer-all

Builds from [iamwavecut/ninfer-all](https://github.com/iamwavecut/ninfer-all) (release `2026-12-14.6`, the one folder
`$InklingBuild` names in `start-ninfer.ps1`; its archive stays in `F:\AI\ninfer-3090\_download\`). The
earlier ninfer-3090 builds (v0.18.0, Don-Chad's, ashalliants's) are deleted. Profiles live in
[ninfer-profiles.json](./ninfer-profiles.json) (its `_about` documents each key); the tray's ninfer submenu has one item
per profile and names the running model from `/v1/models`. Windows needs sm_86 builds; one GPU per model unless a
profile's `gpus` says otherwise.

- **`inkling2-mini-swift`** (the only profile): ukisai's fine-tune that thinks about a third less, GPU 1, 360,448 tokens on
  the `rk8v4` cache, images and `--structured-output`, default effort `max`. Weights `models\swift-inkling2-iq4xs\`
  (16 GB, carries the DSpark and DFlash2 drafters).
- A profile's `gpus` key spreads the routed experts over both GPUs; the KV cache stays whole on GPU 1, so GPU 1's free
  memory bounds the context. No installed profile uses it.
- Each profile answers only under its own model id (`inkling-2-mini-swift`); Pi,
  VS Code and opencode list it. `"vision": false` drops `--vision`. ninfer samples as the original Inkling does, so a
  fine-tune whose card says otherwise needs its values in `args`, as `inkling2-mini-swift` has.
- **Host context cache:** Inkling's is 20 GiB with a cache file (`--host-cache-mib 20480`, `--prefix-cache-file
  F:\AI\ninfer-3090\cache\<profile>.pfx`; 24576 fails to pin). It is saved only on a graceful stop, so
  `stop-ninfer.ps1` posts `/shutdown` with the token in `logs\ninfer-admin-token` before it kills. **Never kill
  ninfer-serve by hand when its cache matters** (README § Inkling's context cache). A changed KV format invalidates the
  `.pfx`.
- A hand launch must stop the router itself and set `NINFER_PORT` (default 8080 is signal-cli's) and `NINFER_GRAFTS=off`
  (the downloader fetches a private graft when a Hugging Face login exists), as the script does.
- Why Inkling is not a router preset, and the llama.cpp comparison (about 2x decode, 2.7x prompt reads, 64K ceiling on
  one card): README § Inkling 2 Mini. A ninfer upgrade: unpack the new build, A/B it against the old with
  `start-ninfer.ps1 -Build <folder>` (which passes no `--prefix-cache-file`, so the installed build's `.pfx` survives),
  change `$InklingBuild`, start each profile, run `test-tool-calls.ps1 -BaseUrl
  http://127.0.0.1:8412 -Model <id>`, then delete the old build and archive.

## Working in this repo

- **Shell:** PowerShell is primary. The Bash tool sees `F:\` as `/f/`. Scripts are PowerShell 7 (`pwsh`).
- **Script style** (match it): `$ErrorActionPreference = 'Stop'`, a header comment with usage and what it needs, paths
  from `$PSScriptRoot`, comments only for the non-obvious why. Read the header of a script before running it; several
  leave a model loaded or expect an idle GPU.
- **`presets.ini`:** keys are `llama-server` flags without the leading `--`. **Never put sampler settings (`temp`,
  `presence-penalty`, ...) in `[*]`**: thinking and non-thinking modes need different values. A `logit-bias` value keeps
  only its first entry (b10951 and b12977) and a repeated key keeps the last, so bias lists cannot go here (README
  "Overthinking logit bias"). Restart the router after editing.
- **Upgrading llama.cpp:** unzip the new build next to the old one, A/B it with `start-router.ps1 -Build <folder>` (one
  boot; the tray passes none), rerun the checks below, then change the `$Build` default and delete the old build.
  The new `llama-server.exe` path gets a Windows firewall prompt on its first listen, and approving it adds Allow
  rules from **any** address: rerun README § Using it from another machine's narrowing command as admin, and remove
  the old build's rules (`Get-NetFirewallApplicationFilter -Program "*<old build>*" | Get-NetFirewallRule |
  Remove-NetFirewallRule`).
- **README conventions:** measurements carry a date and what they were measured on ("Measured 2026-10-04, both GPUs,
  262k context"). Do not state a speed you did not measure; label estimates as estimates. Change one variable at a time,
  at least 3 runs per arm, interleaved, with a settle before each (a cold arm fakes a regression).
- **Untracked, do not commit:** `logs/` (all bench results and server logs live only here), `tray/bin/`,
  `tray-settings.json`, `memory-saver.choices.json`, `load-settings.saved.json`.

## Verifying changes

Script tests: `.\test-model-finder.ps1` (catalog, finder, load settings, remove-model, opencode sync, started Strata size, Pi extension, memory saver, `bench-alternate.py`, `ask-video.py`; no GPUs) and `.\test-switchboard.ps1` (fake
engines). Everything else is verified by running the real thing:

| After | Do |
|---|---|
| Any router model load, any `presets.ini` or build change | `Select-String -Path logs\server.log -Pattern 'retrying without pipeline'`. **A hit means the model loaded degraded** and passes health checks while doing it, so every number from that boot is invalid. Then `nvidia-smi` for the spill check. |
| Editing `presets.ini` or upgrading llama.cpp | `.\test-tool-calls.ps1 -Model <name>` (all presets if no `-Model`). Exit 1 means a run failed. Fixes: a corrected `chat-template-file`, or a newer build. Strata: `-BaseUrl http://127.0.0.1:8411`; ninfer: `:8412`. |
| Comparing drafter lanes or Strata sizes | `.\bench-depth.ps1 -Model a,b` (2k / 52k / 128k context). |
| A new context size | `python bench-needle.py <base url> <entries> <model id>`: a code hidden in a long prompt, found or missed. Aim a few thousand tokens under the context. Watch `nvidia-smi` for the peak meanwhile. |
| Changing Strata's conversation cache, or its engine | `python bench-alternate.py <base url> <model id>`: two long conversations take turns. Each returning turn should show nearly all of its prompt cached; then compare the start log's `VRAM free` lines and the lowest free RAM. |
| Thinking-length or logit-bias questions | `.\bench-thinking.ps1` with arms in `bench\logit-bias-arms.json`, tasks in `bench\tasks-*.jsonl`. |
| Editing the tray or the switching logic | Run `install-tray.ps1`, then exercise it. Script-reachable parts first (status endpoints, the scripts the tray calls). |

Logs: `logs\server.log` (router; `server.prev.log` is the previous boot), `logs\strata.log` (the launcher's capture),
`F:\AI\strata\terminal\strata-<size>.log` (engine), `logs\ninfer.log`. Router status:
`Invoke-RestMethod http://127.0.0.1:8410/models | % data | select id, @{n='status';e={$_.status.value}}`.

## Plans in flight

Open handoffs live in [dev-notes/handoffs/](./dev-notes/handoffs/), one file per piece of work; move a file to
`dev-notes/archive/` when its work is done.

[plans/catchall-test-engine.md](./plans/catchall-test-engine.md): a Load button per unused model in the finder's
unused list, starting a throwaway loopback test engine (:8413) the front door serves once loaded; finder-only
loads, slices S1-S5. Written 2026-12-07; build not started.

[plans/boxel-coexist-profiles.md](./plans/boxel-coexist-profiles.md): profiles that leave 2.5 GB free on GPU 0 for
BoxelBuilder's `gl` tests (the finder's GPU 0 column and "Room for BoxelBuilder" filter are shipped; measuring every
entry and the new profiles need both GPUs free of BoxelBuilder). Written 2026-12-17; Q1 (`qwen4-35b-a3b-q6-par3`, Qwen4
Q6_K_XL with 3 slots) shipped 2026-12-18; M1, P1, P2 not started.

[plans/ubuntu-dual-boot.md](./plans/ubuntu-dual-boot.md), with the how-to in [docs/ubuntu-setup.md](./docs/ubuntu-setup.md):
dual-boot Ubuntu 26.04 on the spare 477 GB NVMe (disk 3) to measure whether Strata gains on Linux. Slices U1-U5; U1 is
Paul's hands-on install and nothing is started. Windows stays the main OS and the four 2 TB drives must not be touched.
After editing the plan or guide, rebuild the phone copy with `python plans/build-ubuntu-page.py
<scratch>/ubuntu-dual-boot.html` and republish it to the artifact URL named in the plan.

## Git

Remote `Pawls/llama-serve` (public), default branch `main`. Work goes through a pull request into `main`. The global
`~/.claude/CLAUDE.md` rules apply: no whole-file reverts, inspect `git diff --stat` before destructive operations,
never merge a PR yourself.
