# llama-serve

Local model serving for Pi (and anything else that speaks the OpenAI API) on this PC's two RTX 3090s.

## What "the router" is

`llama-server.exe` is llama.cpp's program that loads a model onto the GPUs and answers chat requests over HTTP. Normally one `llama-server` = one model, fixed at launch.

The **router** is `llama-server` started in a special mode. It doesn't load a model at startup. Instead it:

1. Reads `presets.ini`, a list of named models (`qwen3.8-27b`, `ornith-35b`, ...), each with its file path and the exact settings that model needs.
2. Listens on `http://127.0.0.1:8410` and tells clients which models it offers.
3. When a request names a model, it **loads that model on demand** (a child `llama-server` process, ~15-60 s), then answers.
4. Only one model is loaded at a time (`--models-max 1`). Asking for a different model unloads the current one first.
5. Keeps a model loaded until told otherwise, unless you pick an idle time in the tray. Then `start-router.ps1` writes `logs\presets.run.ini` (a copy of `presets.ini` plus `sleep-idle-seconds`) and starts from it. An idle model goes to `sleeping` in `/models`: its VRAM is free, the process stays, and the next request wakes it. Tested 2026-10-11 with `gemma4-26b-a4b` at 15 s: VRAM fell to 0 on GPU 1 and the next request answered.

So you never pick flags or load models by hand. You pick a model in Pi, and the router does the rest.

```text
Pi ──> router :8410 ──> presets.ini says how ──> child llama-server with that model on the GPUs
```

## Everyday use

### It starts by itself, in the system tray

A Windows Scheduled Task named `llama-router` starts the **Llama Router** tray app when you log in, and the tray app starts the router without a window. The router uses no GPU memory until a model is requested. If you quit the tray, start it again from the Start menu (**Llama Router**).

The llama icon's color shows the state: grey stopped, blue ready with no model, amber loading or stopping, green model loaded. Click it (left or right) for the menu:

| Menu item | Does |
|---|---|
| GPU memory | Each card's VRAM use when the menu opens |
| **Router**, **Strata**, **ninfer** | One row per engine: its state in words and a dot in the icon's colors, bold while it holds the GPUs. Each opens that engine's models and actions (the next three rows) |
| Router submenu | Click a preset to load it, replacing the current one (a notification says when it's ready or if it failed); **Unload model** frees the GPUs and keeps the router running; **Restart router** after editing `presets.ini`; **Stop / Start router** |
| Strata submenu | Click a size to start Strata with it (the running size is ticked); **Unload model**, **Stop Strata**, **Open Strata app**; see [Strata](#strata-qwen38-flash-next-125b-moe). **Memory saver** closes the background apps you tick to give Strata more RAM; click again to reopen them ([Memory saver](#memory-saver)) |
| ninfer submenu | One model through ninfer-all: Swift Inkling 2 Mini on GPU 1, and **Stop ninfer**. Starting one stops the router and Strata, and stopping it starts the router again. Picking another profile while one runs stops ninfer and starts that one (the router stays down); the running profile is ticked. See [ninfer-3090](#ninfer-3090-measured-2026-10-18) and [Inkling 2 Mini](#inkling-2-mini-measured-2026-11-21) |
| Choose settings before loading | While ticked, a click on any model opens its settings first ([Changing a model's settings](#changing-a-models-settings)). Saved as `ChooseLoadSettings` |
| Model finder | The page that says which models fit ([Using the model finder](#using-the-model-finder)) |
| Open chat in browser | llama.cpp's built-in chat page at `http://127.0.0.1:8410/` |
| Reserve GPU 0 for ComfyUI | Serves only presets pinned to CUDA1, stops two-GPU Strata sizes (and a two-GPU ninfer profile, none installed) and blocks them from starting; restarts the router. Saved as `ReserveGpu0` in `tray-settings.json`, which `start-router.ps1` reads into `logs\presets.run.ini` |
| Settings: Share router on the network | Listens on every interface instead of only this PC, so the laptop can use it; restarts the router. Saved as `ShareOnNetwork`. See [Using it from another machine](#using-it-from-another-machine) |
| Settings: Front door on :8409, Open front-door token | One port that starts whatever engine serves the model a request names. Off by default. See [Using the front door](#using-the-front-door) |
| Settings: Router models: free GPUs when idle, Strata: unload when idle | How long a model sits unused before it frees the GPUs: never, 15 / 30 minutes, 1 / 2 / 4 hours. Defaults: router never, Strata 15 minutes. Saved in `tray-settings.json` and used at the next router or Strata start |
| Settings: Start with Windows | Turns the logon task on or off |
| Logs and files | The router, Strata and ninfer logs, `presets.ini` and the llama-serve folder |
| Quit | Stops the router, Strata and ninfer, and closes the tray |

A model that refuses nothing (uncensored or abliterated, as its publisher ships it) is tagged **no refusals**, in this menu and in the model finder. The tag is `"noRefusals": true` on the model's row in `model-catalog.json`.

If the router is already running when the tray starts (for example in a window), the tray uses it instead of starting another.

### Using it from Pi

1. Run `pi`. It starts on `swift-qwen3.8-27b-dflash2` at `xhigh` thinking (`defaultModel` and `defaultThinkingLevel` in `~\.pi\agent\settings.json`).
2. To switch, type `/model` and choose any model under **llama.cpp**. `/llama` is Pi's router manager: it shows what is loaded and can load and unload models. Don't use its **Download model…**; downloads land in llama.cpp's cache, not under `F:\AI\models\llm\`, and need a preset before the router serves them properly.
3. The first message loads the model (15-60 s). After that, replies are fast.

The footer shows the context size, e.g. `0.0%/262k`, and the thinking level. Pi talks to the router through its built-in `llama.cpp` provider (it reads `LLAMA_BASE_URL`); the older `huggingface/pi-llama` package is not installed, since it registers a second copy of every model and resets the overrides below after the first request.

On its own, Pi treats llama.cpp thinking as on/off and never sends an effort, so the preset's `xhigh` always applied. The Qwen3.8 router models get `modelOverrides` in `~\.pi\agent\models.json` (provider `llama.cpp`) that map Pi's thinking level onto the template's `reasoning_effort`, so `Shift+Tab` cycles off / low / medium / xhigh and the footer shows the effort the model really gets. Pi sends `preserve_thinking: true` for all of them except `qwen3.8-27b-nopreserve`. Each entry pins `"reasoning": true`, because Pi marks a model as able to think only if it was loaded when Pi last read the router's model list; without the pin an unloaded model gets no thinking controls and the preset's `xhigh` applies. The presets with thinking off (`ornith-35b`) are pinned `"reasoning": false` for the same reason, so Pi never turns their thinking on. Checked 2026-10-19 by capturing Pi's request bodies at each level, on a loaded model and on unloaded ones. A new preset needs its own entry there.

Strata models get their context window from the running server: the `strata-context` extension (`clients\pi\strata-context.ts` in this repo, named in `extensions` of `~\.pi\agent\settings.json`) reads Strata's `/health` before each prompt, because Qwen4's 1M sizes and its 3-slot sizes (262K or 384K) share one entry ([Using the front door](#using-the-front-door), "Equal ids"). Moving this repo means changing that path.

### Using it from another machine

1. Tick **Settings → Share router on the network** in the tray. The router restarts on `0.0.0.0:8410`.
2. The firewall decides who gets in. When `llama-server.exe` first listened, Windows created Allow rules for that program on the Private profile from **any** address. Once, in an admin PowerShell, narrow them to the home network and Tailscale:
   `Get-NetFirewallApplicationFilter -Program "*llama-server*" | Get-NetFirewallRule | Set-NetFirewallRule -EdgeTraversalPolicy Block -RemoteAddress 192.168.1.0/24,100.64.0.0/10`
   (Windows makes these rules "Defer to user" for edge traversal, which refuses any address condition; Block is fine, since Tailscale and the LAN are not edge traversal.)
   A new llama.cpp build (`$Build`) is a new program path, so Windows asks again the first time it listens. Click **Allow** (Cancel creates a Block rule and sharing silently stops), then run the command again.
3. On the other machine, use `http://100.112.21.82:8410/v1` (this PC's Tailscale IPv4) as the OpenAI-compatible base URL. The name `pawl-desktop` also resolves to a Tailscale IPv6 address that the router doesn't listen on, and clients that try IPv6 first wait out a timeout. `curl http://100.112.21.82:8410/v1/models` lists the presets.

The router has no API key, so anything the firewall lets through can load models and send prompts. A remote request that loads a model also evicts Strata, like any router load. Untick the item to go back to local only.

### Using the front door

The router, Strata and ninfer are separate servers on 8410, 8411 and 8412, and only one may hold the GPUs. The front door
is a fourth port, **8409**, that hides that: send any OpenAI-style request, name a model, and the tray starts or swaps
whatever engine serves it, waits until it answers, and forwards the request. Nothing else changes; 8410-8412 still work.

1. Tick **Settings → Front door on :8409** in the tray. It is off by default. `GET /v1/models` then lists every router preset, every
   Strata model id and every ninfer id, whether or not that engine is running.
2. **Token.** Every request needs it, from the local PC too (a reverse proxy such as `tailscale serve` arrives from
   loopback, so loopback gets no pass). The tray makes it on first use in `logs\switchboard-token`; **Open front-door
   token** in the menu opens the file. Send it as `Authorization: Bearer <token>` or `x-api-key: <token>`. Anyone with
   the token can take the GPUs from whatever you are running.
3. **From another machine**, once, in an administrator PowerShell: `.\allow-tray-ports.ps1` (URL reservation and a
   firewall rule for TCP 8409 and 8407, the model finder, from the LAN and Tailscale ranges). Then tick **Share router
   on the network** (the front door and the model finder follow it; without the reservation the tray says so and stays local). Base URL
   `http://100.112.21.82:8409/v1`, API key = the token.

```powershell
$h = @{ Authorization = "Bearer $(Get-Content F:\AI\llama-serve\logs\switchboard-token)" }
Invoke-RestMethod http://127.0.0.1:8409/v1/models -Headers $h | % data | % id
Invoke-RestMethod http://127.0.0.1:8409/switchboard/status -Headers $h
```

What it does with a request, and what it will not do:

- **A cold start takes as long as the engine does.** Measured 2026-11-25 over the Tailscale address, one
  non-streaming request each, both GPUs undervolted (850 mV; 1680 / 1650 MHz), switch time from
  `logs\switchboard.log`, then the whole request:

  | Request | Was running | Switch | Request |
  |---|---|---|---|
  | `qwen3.8-27b` (router) | ninfer `inkling-2-mini-2gpu` | 31 s | 32.9 s |
  | `swift-1.5-iq3_s` (Strata) | router `qwen3.8-27b` | 52 s | 54.6 s |
  | `ninfer/qwen3.8-27b` (ninfer) | Strata Swift | 26 s | 26.9 s |

  One run each, so a guide, not a bench; other router presets and Strata sizes load in 15-60 s and 30-110 s. A request with `"stream": true` that is still waiting after 2 s (a switch, or a queue behind another model) gets `: waiting for ...` comment lines every 10 s, so client
  timeouts do not fire; a failed start ends the stream with an error event. A non-streaming request waits in silence, so
  give such a client a timeout over two minutes.
- **One model at a time.** Requests for the model in use run together. A request for another model waits (up to 15
  minutes, then 503) until the replies in flight have ended, so it never kills someone else's answer. Switches run one at
  a time. Replies in flight on 8410-8412 directly are not seen.
- **Reserve GPU 0** is honored: Strata and the two-GPU ninfer profiles refuse with a message.
- `POST /switchboard/free` unloads Strata's and the router's model and stops ninfer (409 while a reply is running);
  `GET /switchboard/status` shows what is up (and `loads`, the outcome of each Load). Every switch and failure is in `logs\switchboard.log`.
- `POST /switchboard/load` with `{"engine": "strata", "id": "swift-iq3_s"}` (the model finder's engine and entry id: a
  router preset id, or the `-Model` name of a Strata size or ninfer profile) starts that engine without sending it a
  request. It answers 202 at once and the switch runs on; `/switchboard/status` then reports
  `loads["strata/swift-iq3_s"]` as `loading`, `ready` or `failed` with the reason. This is what the **Load** button on
  the model finder page calls: the page asks for the token once per browser and keeps it in that browser. The front
  door answers browser (CORS) requests only from `http://<its own host>:8407`, the model finder; the token still
  decides who may do anything. From a laptop that needs the front door on and Share router on the network.
- The same body with `"settings": {"ctx-size": 327680}` changes them for that load, and `POST /switchboard/settings` with
  such a body saves them as the model's defaults (`{}` restores the built-in ones). A setting or value that is not
  allowed is a 400 and starts nothing. See [Changing a model's settings](#changing-a-models-settings).
- A request with no `model` goes to whichever engine is up, or gets a 400.
- **Usage log.** Every request the front door sends on to an engine, or fails to, adds one JSON line to
  `logs\switchboard-usage.jsonl`. At 10 MB the file becomes `switchboard-usage.1.jsonl`, replacing the one before. No
  prompt, reply text or token is written. Requests refused before that (401, unknown model, no model with nothing
  running, too large) and the `/switchboard/*` and `/v1/models` calls are not logged.

  | Field | Meaning |
  |---|---|
  | `time` | When the request arrived, UTC |
  | `client`, `agent` | Caller's IP address; its `User-Agent`, cut to 80 characters |
  | `model`, `engine`, `entry` | The front-door id it named (null if none); the engine and catalog entry that served it |
  | `stream` | Whether it asked for a stream |
  | `status` | The engine's HTTP status, `500` if the engine or the front door failed, `switch_failed` or `client_left` |
  | `wait_s`, `total_s` | Seconds until the engine was ready (null if the client left first), and to the last byte |
  | `prompt_tokens`, `completion_tokens` | From the reply's `usage`, null when the engine sends none |
  | `decode_tps` | The reply's `timings.predicted_per_second`, null when there is none |

  `.\usage-report.ps1 [-Days 7] [-By client|model|day]` sums the file and its `.1`: requests, errors (any status but
  200), prompt and completion tokens, requests without token counts, and the median `wait_s` and `decode_tps`. The window is the last `-Days` times 24 hours;
  with `-By day` it is whole local days, today included.

  All three engines send both: `timings` on every reply, `usage` on every unstreamed one. The router and ninfer add
  `usage` to a stream only when the request asks for it (`"stream_options": {"include_usage": true}`), so a streaming
  client that does not ask is logged with a speed and no token counts (checked 2026-12-17; on Strata, opencode's
  429 streamed requests all have both).

- **Equal ids.** When two engines serve one id, the list shows the second as `<engine>/<id>` (until 2026-12-14
  ninfer's `qwen3.8-27b` was `ninfer/qwen3.8-27b`); the front door sends the engine its own id. Ids match exactly
  first, then ignoring case. Qwen4's seven Strata sizes share `qwen4-35b-a3b-ud-q4_k_xl`: that id goes to whichever size runs, otherwise to the
  1M UD-Q8_K_XL (to the single-card UD-Q4_K_XL while GPU 0 is reserved); `strata/qwen4-35b-a3b-custom-ud-q8-k-xl`,
  `strata/qwen4-35b-a3b-custom-swift-q8-k-xl` (the Swift fine-tune), `strata/qwen4-35b-a3b-custom-abliterated-q8-k-xl`
  (the abliterated backup), `strata/qwen4-35b-a3b-ud-q4_k_xl`, `strata/qwen4-35b-a3b-q8-par3` and
  `strata/qwen4-35b-a3b-swift-q8-par3` (3 conversations at 262K each, Qwen's weights or Swift's), and
  `strata/qwen4-35b-a3b-q6-par3` (3 at 384K, room on GPU 0) always mean that size, and are the seven entries
  opencode's front-door provider lists. On :8411 itself the id cannot pick a size, so opencode's `strata` provider has
  one entry naming all seven, and Pi and VS Code have one for it ("1M, or 3 slots of
  262K or 384K"). **Those shared entries follow the size that runs** (since 2026-12-10), so a client compacts before the
  running size's limit and 1M stays on the solo sizes:
  - `start-strata.ps1` runs `.\sync-strata-size.ps1 -Size <size>` before every launch. It records the size in
    `logs\strata-size`, regenerates opencode's config (the `strata` entry takes that size's context, pictures and
    slots, so the 3-slot size also gets background compaction) and sets `maxInputTokens` on VS Code's entry (context
    less the entry's `maxOutputTokens`: 229,376, 360,448 or 1,015,808). Both clients reload their file by themselves: opencode
    2.4.5's running service showed the new limit within 2 s of the write, both ways (`opencode api GET /api/model`,
    2026-12-10); VS Code watches `chatLanguageModels.json` (read from its code, not watched in the picker). A file is
    written only when its text changes, and replaced in one step. A failed write is a warning and Strata still
    starts.
  - Pi reads the limit itself: `clients\pi\strata-context.ts`, loaded from `extensions` in
    `~\.pi\agent\settings.json`, asks Strata's `/health` at session start, on `/model` and before each prompt, and when
    the loaded model is the active one sets its context window to `max_context` (through `pi.registerProvider`, so
    Pi's own compaction uses it). `models.json` keeps 1M. Checked against a fake `/health`
    (`tray\tests\pi-strata-context.tests.ps1`).
  - Checked on the loaded sizes 2026-12-10 (Pi 1.6.0, opencode 2.4.5, two turns of generated text, ~124k then
    ~105k tokens). On the 3-slot size Pi compacted after the second turn at 229,150 tokens (its line is 262,144 less
    `reserveTokens` 62,144), and opencode, its second turn ending at 241,776, compacted before a small third turn,
    which went out at 123,562 tokens. Neither got a 400. After a switch to the 1M Q8 size, opencode's `strata` entry
    was back at 1,048,576, VS Code's at 1,015,808, and Pi ran the same two turns to 229,239 without compacting. VS
    Code's picker was not looked at.
  - Not covered: Strata started by hand from `run-<size>.bat`, and a start that fails after the clients were told
    (they name the size until the next start). opencode and VS Code then keep the last started size's limit, and past the running size's own context (262K, or 384K on `q6-par3`) Strata answers 400 "request exceeds the context window"; Pi 1.6.0 and
    opencode 2.4.5 each compacted and resent by themselves (tried 2026-12-10 with two attached files of ~170k tokens
    each, with the 1M entries of that day; VS Code not tried). Near the limit Strata also shortens `max_tokens`
    without a word, which the lower limit avoids.

  A first message that is alone larger than the size's context is summarized either way. opencode's front-door
  `strata/<size>` entries each carry their own size's context.
- Toggling **Share router on the network** moves the front door's listener, but waits until its running replies
  have ended (closing a listener aborts them).
- Clients keep their current configs; to use the front door, point their base URL at 8409 and give them the token
  (none of their configs are in this repo).
- **opencode** has a `llama-serve` provider for it, written by `.\sync-opencode.ps1` beside the three direct ones
  (`llama-router`, `strata`, `ninfer`; opencode reloads the file by itself). It lists every model id of `GET /v1/models`
  (checked against the live list 2026-11-25: 26 ids, no difference), so `opencode run -m llama-serve/swift-1.5-iq3_s#high "..."`
  or `-m llama-serve/inkling-2-mini-swift "..."` starts that engine. The token is not in `opencode.jsonc`: the provider's
  `headers.Authorization` is `Bearer {file:F:/AI/llama-serve/logs/switchboard-token}`, which opencode reads when it loads
  the config. (`settings.apiKey` with `{file:}` sent no request at all in opencode 2.4.1; the header does.) The front
  door must be ticked in the tray. Add `--archived` to `opencode run` for scripted runs.
- **Background compaction in opencode: only on the 3-slot sizes and ninfer.** opencode writes the compaction summary in the
  background as a session nears its limit; on a one-slot server that request blocks the live turn. The global switch
  (`compaction.background`) is not per model, so `sync-opencode.ps1` removes it and gives every one-slot router and Strata entry
  `"settings": { "cache": { "ttl": "1s" } }`: opencode skips the summary when the last reply is older than the ttl less
  30 s (read from opencode 2.4.5's code). ninfer's entries get `30m`, the only ttl it accepts, so opencode compacts them in the background. Of Strata's sizes only the three 3-slot sizes, `strata/qwen4-35b-a3b-q8-par3`,
  `strata/qwen4-35b-a3b-swift-q8-par3` and `strata/qwen4-35b-a3b-q6-par3`, go without, so with all 3 slots busy a summary waits for one. Seen in Strata's log 2026-12-10, on a session of ~180k tokens: the 3-slot size's entry
  sent a summary request beside the reply, a one-slot entry on the same server sent only the reply. Compaction at the
  limit itself is unchanged on every model.
- **What "default" means in opencode's effort picker.** Picking no variant sends no effort, so the server's own default
  applies. Each is pinned since 2026-11-30: router Qwen3.8 and Muse Glimmer 1.5 presets `xhigh` (`chat-template-kwargs` in `presets.ini`),
  every Strata config `high` (`"reasoning_effort"` in each `strata-*.json`; Strata accepts only none, low, medium and
  high there, and `xhigh` made it exit at start; it serves `high` to the Qwen sizes as `xhigh`, so they match the
  router), Swift Inkling `max`, ninfer Qwen3.8-27B `xhigh` since 2026-12-06 (`--default-reasoning-effort` from each profile's `effort` in `ninfer-profiles.json`; Inkling's own template defaults
  to 0.9 = high, while Strata's server would otherwise pick `low`). Checked 2026-11-30, spot checks and not a bench:
  with no effort, Strata Inkling's reply (`strata-inkling-2-mini-sq-20.json`, engine 0.1.69, one sample per arm) was
  identical to `high`'s (3,220 reasoning characters, 1,442 tokens; `low` gave 671 / 532); on ninfer
  (`inkling2-mini-2gpu`, three rounds, one sample per arm each) the default tracked `high`, not `low`. Chat settings
  saved in Strata's web app replace the config's value for every client (`strata-<size>.shared-settings.json` beside
  the config; delete it to undo).
- **How long a reply may run in opencode.** opencode sends `max_tokens` from a model's `limit.output` (32,000 when
  there is none, at most 256,000 in opencode 2.4.5), and that counts thinking and answer together. Strata keeps a
  quarter of it for the answer, so with no limit the thinking stops at 24,000 (`thinking: N of budget 24000 (max
  32000)` in `logs\strata.log`). `sync-opencode.ps1` gives Qwen4's entries 393,216, from Qwen's model card (262,144
  of thinking plus 131,072 of answer); opencode cuts that to 256,000, which leaves 192,000 for thinking. Added
  2026-12-07. The Qwen3.8-27B presets and the ninfer profile (tunes included) get the same 393,216 since 2026-12-08:
  on one build prompt the Swift MTP, Swift DFlash2 and Qwen DFlash2 runs at `xhigh` each used all 32,000 on the first
  reply. opencode also trims `max_tokens` to what is left of the context, and the limit does not move where
  compaction starts (read from opencode 2.4.6). A thinking loop now runs correspondingly longer before it is cut:
  stop it by hand. The Muse Glimmer 1.5 presets get 131,072 (our choice: its hardest coding tasks ran past 65,536).
  Other models keep opencode's default.

Tests: `.\test-switchboard.ps1` runs the proxy against fake engines on loopback ports (no GPU use).

### Using the model finder

Tray menu: **Model finder (which models fit)** opens `http://127.0.0.1:8407/`, a page that lists every router
preset, Strata size and ninfer profile and drops the ones that miss what you need: the context (a slider from 8K to
1M, or type `32k`, `262144` or `1M`), **the least accurate quant to accept** (below), images, GPU 1 only (ticked by itself while Reserve GPU 0 is on), engine,
thinking, code-only drafter lanes, a minimum speed and **room for BoxelBuilder** (below). Models tagged **no refusals** (uncensored) carry that badge
beside their name, and **Only no-refusal (uncensored) models** lists just those. Click a column heading to sort by it (numbers start largest
first, text A to Z; click again to reverse; a missing value stays last either way). **Columns** shows or hides each
column and moves it up or down; dragging a heading onto another also moves it, just before that one. The search field
filters both lists: every word must match, either as letters in order in the id, model id, family or location
(`ink swft` finds `inkling2-mini-swift`, `q4 qwen` the 4-bit Qwen sizes) or as the start of a word in the description.
The model an engine is serving now is marked **loaded**, and the list of models that do not fit says what each one
misses. Filters, column order, hidden columns and the sort are kept in the browser between visits; the search is not. The page itself only reads; each row that is not loaded has a **Load** button that
asks the front door to start it (below), and every row has a **Delete** button (see Deleting a model, below).

Context, images, GPUs and thinking are read from the files the engines start with (`presets.ini`, the Strata
configs, `ninfer-profiles.json`, through `model-sources.ps1`). Descriptions and measured speeds are in
`model-catalog.json`; add a row there for a new preset (`.\test-model-finder.ps1` fails and names any preset
without one). The tray rebuilds the list with `model-catalog.ps1` when one of those files changes. Tests:
`.\test-model-finder.ps1` (no engine, no GPU). With **Share router on the network** ticked and
`.\allow-tray-ports.ps1` run once as administrator (see [Using the front door](#using-the-front-door)), the page also
answers on the LAN and Tailscale at `http://<this PC>:8407/`. It needs no token: it lists only what a router client
could list (the Load button below needs the front-door token, not the page). Without the reservation the tray says so (at every start while Share is ticked) and the page stays on this PC. If you
ran the older `allow-switchboard.ps1`, run `allow-tray-ports.ps1` once: it adds port 8407.

**Quant accuracy.** The vertical slider has one stop per quant installed, most accurate at the top; it keeps the quant it
stands at and everything above it. The number beside each stop is how many models at that quant pass the other filters.
At the bottom it filters nothing. The quant is read from the weights file's name (`UD-` dropped). The order follows
three published tables that each measured many quants of one model (named at `QUANTS` in `web/model-finder.js`; `.\test-model-finder.ps1` fails on an installed quant missing from it). It
says how closely a file follows its own full model, not which model is better: the top stop hides every Flash-Next, the family with the highest published GPQA score here.
The **Quant** column links to a published measurement where one exists (`quants` under `families` in
`model-catalog.json`: KL divergence and how often the next token matches the reference
each row names: BF16, or Q8_0 for Flash-Next). Each publisher used its own
test, so those figures compare within a family only, and the filter does not use them.

**Room for BoxelBuilder.** The **GPU 0 free** column is what a model leaves free on the desktop card once loaded;
BoxelBuilder's `gl` test tier needs 1.5 GB there for one lane and 2.5 GB for four (measured 2026-12-14, § Flash-Next
IQ3_XXS with room on GPU 0). The filter keeps models that leave 1.5 or 2.5 GB. A model on GPU 1 alone shows **all** and
always passes; one nobody measured shows a dash and is hidden by the filter unless **Keep models nobody measured** is
ticked. The figures are `gpu0Free` rows in `model-catalog.json`, each with a note saying where it came from: most are
the engine's own `VRAM free with everything loaded` start-log line, an estimate (it differed from `nvidia-smi` before),
and none was taken while BoxelBuilder ran, so a lane's own VRAM is not in them. A figure read right after a load is an upper bound (stock IQ3_XXS read 1,791 MiB after load and a lane later saw 265), so a row marked `"estimate": true` must clear each bar by 1,024 MiB; a row measured after a long request drops the flag. Router presets have no figure yet.
Plan: [plans/boxel-coexist-profiles.md](./plans/boxel-coexist-profiles.md).

**Deleting a model.** **Delete** asks the front door what removing that entry would do and shows it before anything
happens: every file it deletes with its size and every other path that names it (a hardlink in `models\llm\hub`, the
hub's snapshot links), the files it keeps because another entry uses them, and the files its entry is taken out of.
The confirm button names the space it frees ("Delete 17.6 GB"). Files are deleted for good, not moved to the Recycle
Bin. Then the entry goes from its launch file (a `presets.ini` section with its comment block; a Strata size's config,
run script and log; a `ninfer-profiles.json` profile), from `model-catalog.json`, from Pi's `models.json` and VS Code's
`chatLanguageModels.json` when nothing left on that engine serves its model id, and from opencode
(`sync-opencode.ps1`), so this repo is left with uncommitted edits. The front door refuses while that model is loaded
or an engine is switching, and the router keeps serving a deleted preset until its next start. The same removal from
a terminal: `.\remove-model.ps1 -Engine router -Id <preset> -WhatIf` prints the plan, and without `-WhatIf` runs it
(`-Engine strata -Id <size>`, `-Engine ninfer -Id <profile>`). It refuses to remove the last ninfer profile.

**Disk use.** **Disk** is what an entry's files take, each file once however many hardlinks name it (a
`models\llm\hub` blob linked into a repo folder counts once; a hub snapshot link counts nothing). **Frees** is the part
no other entry uses, so what Delete gives back. **Location** is the folder of its model file. A Strata size also counts
the files its engine reads from beside the model with no flag naming them: Inkling's `dflash2.safetensors` drafter,
`tokenizer.json`, `config.json` and `chat_template.jinja`.

**Files no model uses.** The **Not used by llama-serve** list, below the models, shows what sits under the model
folders that no router preset, Strata size or ninfer profile uses, largest first (click **Size** to reverse): each
`<publisher>\<repo>` and `hub\models--*` folder of `F:\AI\models\llm` (not `xet`, a download cache), each child of
`F:\AI\Strata-data\models` and `packs` (not `mtp`, Strata setup's store, which rebuilds the `rt` folder the configs name
from the rest and downloads what is missing), and of `F:\AI\ninfer-3090\models` and `cache`, and every ninfer build
folder but the two `start-ninfer.ps1` runs, plus `_download`. A folder none of whose files is in use is one row; a
folder that is partly in use lists its unused files of 1 MiB or more. Each row says what to weigh before deleting:
LM Studio or another app may use a `models\llm` folder, Strata setup may download a `Strata-data` file again, a ninfer
build is old. A GGUF shard counts as in use when another shard of its set is (Qwen4's UD-Q4_K_XL shard 1, which its
config does not run but setup lists as part of the install). Its **Delete** uses the same
dialog, and the front door deletes only a path a fresh scan still lists, with every hardlink and snapshot link of each
file and a file's `.done` marker. From a terminal: `.\remove-model.ps1 -UnusedPath <path> [-WhatIf]`.

**Context caches.** Each ninfer profile saves its conversations' context to `F:\AI\ninfer-3090\cache\<profile>.pfx`
when it stops (up to ~20 GB each, 50 GB for the four on 2026-12-05). The **Context caches** list shows them with a
**Clear** button, which deletes the file: nothing permanent is lost, the next long conversation reads its prompt again.
Clear is off while ninfer runs, because a running ninfer writes its cache on shutdown over a cleared one. A cache of a
profile that no longer exists shows under Not used instead. From a terminal: `.\remove-model.ps1 -CachePath <file>`.

**Benchmark columns.** Each model shows the scores its publisher gives, on its own page or on the page of another of its models (read 2026-11-27, the newest 2026-12-21), for the
full-precision model: the quant and drafter lanes this PC runs share that number, and none of it was measured here.
Sorting by a benchmark's column puts the highest score first and shows a line on what it tests and what a higher
number means; a score links to the page it came from and its tooltip names the model and harness. The page opens
sorted by the benchmark the most model families report (GPQA Diamond) until you pick a sort. Publishers run different
harnesses, so a few points apart is a tie. A dash means the publisher gives no number: `qwen3-coder-30b` (its card
shows scores only as an image) and `qwen3.8-fable-q5` (a merge with only third-party runs of other tests). Scores and
the benchmark descriptions are the `families` and `benchmarks` tables of `model-catalog.json`; a benchmark gets a
column once two model families report it (the lanes and quants of one model count once). Left out: benchmarks that need images, C-Eval, the math contests AIME and HMMT, and scores a publisher measured
for someone else's model.

### Changing a model's settings

Any router preset, Strata size or ninfer profile can load with other settings (context, micro-batch, drafter length,
thinking effort, KV format, VRAM reserves, sampling and more) without editing its launch file:

- **Model finder:** every row has a **Settings…** button (it needs the front door, as Load does).
- **Tray:** tick **Choose settings before loading**; a click on a model then opens the same dialog.

The dialog opens with the settings in force. A changed one is highlighted, with its built-in value and a **Reset**
beside it. A context can be typed as `320k` or `1M`. **Load once** uses the settings for that load only: the next normal
load goes back. **Save as default** keeps them for every load, client requests included, and loads nothing.
**Restore defaults** goes back to what llama-serve ships with. A model that differs is marked: **custom**,
**custom, this load** or **custom at next load** in the finder (hover for old and new values), `(custom settings)` in
the tray.

**Where they live.** `presets.ini`, the Strata configs and `ninfer-profiles.json` hold the built-in values and are never
written. Saved changes are in `load-settings.saved.json` (untracked), one load's in `logs\load-once-<engine>.json`, and
what each engine was started with in `logs\running-<engine>.json`. The router runs on `logs\presets.run.ini`, which
`write-router-presets.ps1` generates; the tray rewrites it and calls `GET /models?reload=1`, so the router does not
restart. Strata and ninfer restart, as they do for another model. Which settings can change, with their ranges, is
`load-settings.json`: add a row there to offer another. Paths, ports, devices and commands are left out on purpose, since the
front door takes these values from the network.

**What to know:**

- A saved context also goes to opencode, VS Code and Pi. One used for a single load does so on Strata only.
- A one-load change on ninfer leaves the profile's saved context cache file alone. Saving another KV format clears it once.
- The router gets a restored or newly saved setting once the model it is for is unloaded; reloading earlier would unload it.
- Starting Strata by running `run-<size>.bat` uses the built-in settings.
- A Strata size with changed settings runs on a copy of its config that every start writes again, so a change made in
  Strata's own Settings page for such a size is lost. Change it here, or in `F:\AI\strata\terminal\strata-<size>.json`.
- With more than one slot, the router divides the context among them, and the clients get one slot's share.
- An edit of `presets.ini` reaches the running router by itself once no model is loaded, or at the next load.

**A model that does not fit fails to load.** Alone on a card, a model that is too big is refused by CUDA. When another
program holds part of the card, Windows lets both in and moves one of them out, and the model used to run several times
slower without a word. The tray now checks every load that finishes, whoever asked for it: if more than 256 MiB of the
engine's memory was moved out, it unloads the model, the load fails with that reason, and a notice says so. If another
program takes the card later, a notice says that and the model stays loaded. The check reads Windows' `GPU Process Memory`
counters: Total Committed less Local Usage less Non Local Usage. Measured 2026-12-20 on GPU 1, driver 621.47: 0 MiB for
Glimmer Q4 at 262k and 512k and for the single-card Qwen4 (with 12 GB of pinned RAM), 3,978 MiB for a process 4 GiB
of which was pushed out, and 22.3 GB for Glimmer Q4 loaded beside a program that kept using 6 GiB: that load failed after 35 s.
Swift 1.5 on Strata, across both cards with 27 GB of pinned RAM, read 0 MiB on each (2026-12-21).

### Using it from VS Code chat

VS Code's own chat lists every router preset (group **llama.cpp Router**) and Strata (group **Strata**) in its model picker. They come from VS Code's custom endpoint provider, configured in `%APPDATA%\Code\User\chatLanguageModels.json`. That file was generated from `presets.ini` on 2026-10-04: image support and context sizes come from each preset, and tool calling is on for all. After adding a preset, add its entry there too, or regenerate the file. One number per entry is kept by script, so a hand edit of it does not last: `maxInputTokens`. A Strata start sets the started size's (`sync-strata-size.ps1`; [Using the front door](#using-the-front-door), "Equal ids"), and saving a router preset's or ninfer profile's settings sets that entry's (`sync-clients.ps1`).

### Start, stop, restart

The tray menu covers these. From PowerShell:

| To | Run |
|---|---|
| Start the tray (and the router), as at login | `Start-ScheduledTask llama-router` |
| Stop (frees both GPUs; the tray stays and shows it stopped) | `F:\AI\llama-serve\stop-router.ps1` |
| Restart (after editing `presets.ini`) | stop, then start from the tray menu |
| Start in a visible window, to watch the log live | `F:\AI\llama-serve\start-router.ps1` (Ctrl+C stops it) |
| Is it running? | `Invoke-RestMethod http://127.0.0.1:8410/models \| % data \| select id, @{n='status';e={$_.status.value}}` |

**Stop the router before gaming, ComfyUI, LM Studio or Unsloth Studio** if a model is loaded. Nothing coordinates GPU memory between these programs.

To free the GPUs but keep the router running, unload just the model:

```powershell
Invoke-RestMethod http://127.0.0.1:8410/models/unload -Method Post -ContentType application/json -Body '{"model":"qwen3.8-27b"}'
```

## The models

Every model below was loaded and checked on 2026-09-14: correct answer, image test where it has vision, clean load log, and VRAM under the limit. Speeds are net tok/s at 2k context, code / prose, from [bench-depth.ps1](./bench-depth.ps1) on 2026-12-06: an 800-token code and a 1,000-token essay reply, thinking off, 3 measured runs, one round per preset (an estimate), b10951, driver 621.47, both GPUs undervolted, every preset in the same two back-to-back runs (`logs\bench-depth-20261206-0606.txt` and `-0630.txt`). The `muse-glimmer-1.5` rows are from real 1,200-token replies on b13494 instead (2026-12-19; Q5 2026-12-21): told to run past the end of its answer, as `bench-depth.ps1` does, Glimmer repeats itself and the drafter guesses that too well. The figures in parentheses are from earlier runs, dated. Until 2026-12-06 the rows without a drafter suffix showed one short coding reply each (Ornith 176 and Muse Glimmer 90 t/s, 38-39% above this run), and the drafter rows a 2026-09-14 benchmark. These are b10951 figures; on b12977 the three presets remeasured were 2-27% faster (§ llama.cpp b12977 against b10951).

| Pi name | What it is | Context | Images | Thinking by default | Speed | GPUs |
|---|---|---|---|---|---|---|
| `qwen3.8-27b` | Default. Best all-rounder, the most-validated config | 262k | yes | on | ~60 code / ~50 prose | both |
| `qwen3.8-27b-dflash2` | Same model, DFlash2 speed-up drafter; faster than the default on code, most at long context, slightly slower on prose | 262k | yes | on | ~71 code / ~47 prose (~42 at 128k, 2026-09-14) | both |
| `swift-qwen3.8-27b-dflash2` | Swift 1.5: Qwen3.8 retrained to think less (a 50-task set 1.7x sooner than `qwen3.8-27b-dflash2`, as many solved; [measured 2026-12-17](#swift-15-27b-against-unsloth-31-ud-q5_k_xl-measured-2026-12-17)) | 262k | yes | on | ~79 code / ~51 prose (~52 / ~32 at 128k, 2026-09-28) | both |
| `qwen3.8-27b-nopreserve` | Same as default, but earlier turns' thinking is dropped (BoxelBuilder) | 262k | yes | on | ~62 code / ~50 prose | both |
| `qwen3.8-fable-q5` | Qwen3.8 fine-tune tuned for coding (uncensored) | 262k | yes | on | ~58 code / ~47 prose | both |
| `qwen3-coder-30b` | Coding-only, never thinks | 262k | no | n/a | ~133 code / ~134 prose | both |
| `qwen3-coder-30b-dflash` | Same, with a DFlash drafter: much faster on code, much slower on prose | 262k | no | n/a | ~166 code / ~57 prose | both |
| `ornith-35b` | Fast MoE with a built-in speed-up drafter | 262k | yes | off | ~127 code / ~106 prose | both |
| `muse-glimmer-1.5-q4` | Muse Glimmer 1.5 30B, 4-bit, with a DFlash2 drafter ([measured 2026-12-19](#muse-glimmer-15-measured-2026-12-19)) | 320k | yes, and video | always reasons | ~80 code / ~63 prose | GPU1 only |
| `muse-glimmer-1.5-q5` | The same at UD-Q5_K_M ([fits GPU 1 with little to spare](#q5-and-q6-on-gpu-1-measured-2026-12-21)) | 262k | yes, and video | always reasons | ~66 code / ~55 prose | GPU1 only |
| `muse-glimmer-1.5-q8` | The same at Q8_0, with about 6 GB of GPU 0 left free | 512k | yes, and video | always reasons | ~50 code / ~38 prose | both |

The text-only one-card lanes `qwen3.8-27b-single` and `gemma4-26b-a4b-single` were removed on 2026-12-05 (Paul's call: a lane goes only when a member of its own family bests it; the Qwen one freed 17.6 GB, the Gemma one shared its file with `gemma4-26b-a4b`). On GPU 1 alone use `muse-glimmer-1.5-q4` or `-q5`, ninfer's Swift Inkling 2 Mini, or the single-card Qwen4 on Strata (ninfer's Qwen3.8-27B was removed 2026-12-14, below). Swift 1.5's MTP lane `swift-qwen3.8-27b` was removed on 2026-12-09: on b12977 its DFlash2 sibling was faster on code and prose at every depth (below). It shared its model file with `swift-qwen3.8-27b-dflash2`, so nothing was freed on disk. **Gemma 4 went on 2026-12-14** (Paul's call, an exception to the family rule; try again with Gemma 5): `gemma4-26b-a4b` (~100 / ~100 tok/s) and `gemma4-31b-mtp` (~51 / ~41) trailed the best Qwen family on each benchmark the catalog held (GPQA Diamond 82.3 / 84.3 against Flash-Next's 91.7, LiveCodeBench 77.1 / 80.0 against 91.9, HLE 8.7 / 19.5 against 35.9, MMLU-Pro 82.6 / 85.2 against Swift Flash-Next's 87.2; the 31B did beat Swift Qwen4-35B-A3B on LiveCodeBench and MMLU-Pro), no front-door request had used them, and 37 GB were freed. Their measurements below stay as records.

**Keeping GPU 0 for ComfyUI:** tick **Reserve GPU 0 for ComfyUI** in the tray. The router restarts and lists only the GPU1-only presets (those whose `device` and `spec-draft-device` lines all say `CUDA1` in `presets.ini`; now only `muse-glimmer-1.5-q4` and `muse-glimmer-1.5-q5`). With either loaded, image projector included, GPU 0's memory does not change. Ticking it also stops a two-GPU Strata size, and those cannot start (from the tray, the front door or `start-strata.ps1`) while it is ticked; a size whose config says `"gpu": 1` (the single-card Qwen4) keeps running and can start. Untick it to get the full list back. Clients that name a hidden preset get an error until then.

Names ending in `-dflash`, `-dflash2` or `-mtp` are the same model plus a small "drafter" that guesses tokens ahead for the big model to check. The output is the same model's; only speed changes. A drafter that guesses code well can guess prose badly, so the `-dflash` coder and 26B lanes are for coding sessions.

### llama.cpp b12977 against b10951 (measured 2026-12-09)

The router moved from b10951 to b12977 (release v1.1.1, 2026-12-04, CUDA 13.5 build) on 2026-12-09, with `presets.ini` unchanged. Measured with `bench-depth.ps1` on both GPUs, driver 621.47, both cards undervolted (1680 / 1650 MHz at 850 mV): 3 rounds alternating which build went first, 5 measured runs per cell per round, so each figure is the median of 15 runs. Net tok/s, b10951 → b12977:

| Preset | Reply | 2k | 52k | 128k |
|---|---|---|---|---|
| `swift-qwen3.8-27b-dflash2` | code | 77.0 → 95.1 (+24%) | 65.3 → 76.6 (+17%) | 52.3 → 57.7 (+10%) |
| | essay | 48.4 → 61.4 (+27%) | 40.2 → 47.3 (+18%) | 32.9 → 36.6 (+11%) |
| `swift-qwen3.8-27b` (MTP, since removed) | code | 66.0 → 69.8 (+6%) | 51.3 → 53.7 (+5%) | 38.7 → 39.9 (+3%) |
| | essay | 52.7 → 56.3 (+7%) | 42.2 → 42.9 (+2%) | 31.1 → 32.1 (+3%) |
| `gemma4-26b-a4b-dflash` | code | 156.7 → 173.4 (+11%) | 130.2 → 143.3 (+10%) | 105.5 → 111.0 (+5%) |
| | essay | 64.7 → 70.1 (+8%) | 54.5 → 57.9 (+6%) | 42.6 → 44.8 (+5%) |

Prompt reads (median of 6 per cell) were 5-29% faster (29% for Gemma at 2k, 2,371 → 3,061 tok/s): at 52k, 973 → 1,097 tok/s for the DFlash2 lane, 968 → 1,062 for the MTP lane (`swift-qwen3.8-27b`), 2,343 → 2,733 for Gemma. Drafter acceptance and peak VRAM did not change (within ~200 MiB per card). The DFlash2 gain is the largest, so DFlash2 now leads the MTP lane on prose too. No boot on either build hit `retrying without pipeline`. `test-tool-calls.ps1` passed 3/3 on all 14 presets on b12977, every one loaded without a spill (highest card 23,206 MiB, `gemma4-31b-mtp`). The other rows in the table above were not remeasured. Logs: `logs\upgrade-20261209-1034\` (`summary.txt`, per-arm bench and tool-call output, server logs).

"Thinking by default" is the preset's setting. **Pi overrides it** on the Qwen3.8 models: Pi sends its own thinking level, and Pi's choice wins. Press `Shift+Tab` to change it (off for fast answers); that also sets the effort (low / medium / xhigh). On the other presets Pi sends nothing and the preset decides (see the pins above). In Hermes, `hermes --provider llama-router` with `/reasoning low|medium|xhigh` sends a top-level `reasoning_effort`, which the router passes to the template like the kwarg (checked 2026-10-19 with `/apply-template`; the Hermes request itself was read from its code, not captured). The template rejects any other value with an HTTP 500; the local `pawl-patches` Hermes plugin lowers other levels to the nearest one the provider declares (`high` becomes `medium`). `qwen3-coder-30b` has no thinking mode, and Muse Glimmer always reasons: its template takes `low`, `medium`, `high` or `xhigh` and answers any other level, `none` included, with an HTTP 500.

### Muse Glimmer 1.5 (measured 2026-12-19)

Meta's 30B dense model (text, images and video in, native 1M context) replaced Muse Glimmer 1.0 on 2026-12-19. Files: Unsloth's `UD-Q4_K_XL` and `Q8_0`, one drafter and one image projector for both, in `F:\AI\models\llm\unsloth\Muse-Glimmer-1.5-30B-GGUF`. It needs llama.cpp b13489 or newer. Everything here is on b13494, both cards undervolted (1680 / 1650 MHz at 850 mV), effort `xhigh`.

| | `muse-glimmer-1.5-q4` | `muse-glimmer-1.5-q8` |
|---|---|---|
| GPUs, context | GPU 1 alone, 327,680 (262,144 until 2026-12-21) | both (38 / 62), 524,288 |
| Free on GPU 0 / GPU 1 at the peak | untouched / 1,055 MiB | 5,610 / ~1,500 MiB |
| Decode: code / bug hunt / prose / 55k-token question, tok/s | 80 / 71 / 63 / 77 | 50 / 45 / 38 / 50 |
| Prompt reading at 55k tokens, tok/s | 1,312 | 1,947 |
| A code hidden in a near-full prompt | found at 321,308 tokens (415 s) | found at 509,222 tokens (606 s) |
| Tool calls, image text, a line of a 1080p screenshot, a known video | 3/3, all right but the video | the same |

Decode is the median of 3 interleaved rounds on 1,200-token replies; Q4's speeds and full prompt are from 2026-12-21 at 327,680. On the known video both models named every shape and text at the right time, and both wrongly said a level-moving square drifts downward.

**On a harder coding set Q4 solved the most of the models run** (Strata's 125B sizes were not)**.** The 50-task set is saturated (both 27B models solve 147 of 150), so this one is 24 LiveCodeBench problems rated hard (18 AtCoder, 6 LeetCode, March-April 2025), graded by their hidden tests. Each got one try with a 65,536-token cap on thinking and answer together. Problems that ran into the cap got a second try with a higher one, 196,608 unless noted:

| | Solved at 65,536 | Ran into the cap | Solved after the second try | Hours, both tries |
|---|---|---|---|---|
| `muse-glimmer-1.5-q4` | 17 | 5 | **22** | 4.2 |
| `muse-glimmer-1.5-q8` | 18 | 4 | not run | 3.4 |
| Glimmer 1.5 NVFP4 on ninfer | 19 | 4 | not run | 3.1 |
| `swift-qwen3.8-27b-dflash2` | 16 | 6 | 18 | 8.2, one of them lost to a timeout |
| `qwen4-35b-a3b-custom-ud-q8-k-xl` on Strata, engine 0.1.79 | 11 | 12, one still solved | 14 | 3.8 |
| `inkling2-mini-swift`, ninfer's own sampling, effort `max`, 131k then 262k context | 11 | 8 | 15 | 4.1 |
| `inkling2-mini-swift`, its card's sampling, effort `max`, 262k context | one try at 245,760 | 2 | 12 | 3.2 |

- **What it shows.** A gap of a problem or two is luck, so the three Glimmer builds are level at the first cap. After the second try Q4 is 4 ahead of Swift 27B, which needed longer: on the 15 problems both solved at the first cap, Q4 took 3,127 s against 7,039 s. Inkling is well behind.
- **Limits.** 24 problems, public since 2025, so any of these models may have seen them. A second try is also a second draw, which a problem failed under the cap did not get: two of the added solves (Q4's `abc398_g`, Swift 27B's `arc195_d`) took under 65,536 tokens. Runs that had one GPU each (Q4, NVFP4, Inkling) shared the PC with another run part of the time.
- **Swift Inkling's sampling was wrong until 2026-12-20.** ninfer uses the original Inkling's published default (temperature 1.0, with `top_k` 64, the most its sampler keeps), but ukisai's card for the Swift version asks for `top_p` 0.95 and `top_k` 20. `ninfer-profiles.json` now passes them. One run with them showed no gain (12 against 15), but the two runs also differ in cap and number of tries.
- **Qwen4 needs a much higher `max_tokens`.** Strata ends its thinking at three quarters of `max_tokens` and makes it answer, so a cap shows up as broken code, not as a cut-off reply. Its second try had 393,216, its card's 262,144 of thinking plus 131,072 of answer, and one problem took 273,796 tokens. One of the 11 kept its result from a try at 196,608, which ended by itself.
- One Swift 27B second try was repeated with a 245,760-token cap and took 57,104: its first attempt died at the router's one-hour limit on a reply that is not streamed (`--timeout`, 3,600 s by default).

- **Contexts that fit.** Q4 at 384k leaves 485 MiB of GPU 1 with a full prompt and a picture, and 512k does not fit. Q8 at 640k leaves 4,954 / 715 MiB (GPU 0 / GPU 1), 768k 3,820 / 407, and the full 1M loads with 2,713 / 395 (micro-batch 256), so 512k is the most with real slack on both cards and room for BoxelBuilder.
- **Pipeline parallelism is off on Q8** through an `override-tensor` pattern that matches nothing. It kept four copies of the compute buffers, about 2.7 GB a card at 512k; without it prompts read 3% slower (1,947 against 2,013 tok/s). This is the chosen kind: `retrying without pipeline` never appeared in a log.
- **Drafter length.** Q4: 69.5 tok/s guessing 3 tokens ahead, 71.0 at 4, 69.8 at 6, 65.5 at 8. Q8: 45.8, 45.3 and 46.8 at 3, 4 and 6, a tie. Without a drafter Q4 runs at ~44.
- **On ninfer-all** (Meta's NVFP4 file, one GPU): build 2026-12-21.1 ties the router on decode and reads prompts 24% slower, so Glimmer stays on the router. Measured 2026-12-21, 262k context, int8 KV cache, its default 7 drafts, 3 interleaved rounds, code / bug hunt / prose / 54k-token question: ninfer 90 / 71 / 65 / 68 tok/s, router 80 / 71 / 67 / 78; prompts at 54k tokens 993 against 1,311. With `--nvfp4-w4a8-int` 72 / 60 / 53 / 59, prompts at 1,179. The 2026-12-19.6 build ran at 52 tok/s, 61 with that flag.
- **More context or a larger micro-batch on Q4** (2026-12-21, 3 interleaved rounds, then one prompt about 6,000 tokens short of the context with a 3840 x 2160 picture; every arm found the code in the text and the one in the picture). Decode differences are within the spread between rounds, but 2,048 was lowest on average. Speed is the harmonic mean of the four workloads:

  | Context, micro-batch | Decode, tok/s | Prompts at 54k / near-full, tok/s | Near-full prompt and answer | Lowest free on GPU 1 |
  |---|---|---|---|---|
  | 262,144, 512 (the preset until 2026-12-21) | 73.8 | 1,312 / 859 | 299 s for 255,724 tokens | 1,625 MiB |
  | 327,680, 512 (the preset since) | 72.3 | 1,312 / 778 | 415 s for 321,308 | 1,055 MiB |
  | 393,216, 512 | 72.5 | 1,314 / 710 | 547 s for 386,924 | 485 MiB |
  | 262,144, 1,024 | 73.4 | 1,370 / 919 | 280 s for 255,724 | 1,193 MiB |
  | 262,144, 2,048 | 70.7 | 1,392 / 939 | 274 s for 255,724 | 237 MiB |

- **The same run moved the router from b12977 to b13494.** All eight other presets passed `test-tool-calls.ps1` 3/3, no boot fell back, and `swift-qwen3.8-27b-dflash2` kept its speed (mean of three interleaved rounds 52.8 tok/s on b13494, 52.4 on b12977).

Logs, the hard task set and its runner: `logs\glimmer-1.5-20261219\`; the 2026-12-21 runs: `logs\glimmer-1.5-20261221\`.

#### Q5 and Q6 on GPU 1 (measured 2026-12-21)

`muse-glimmer-1.5-q5` is Unsloth's `UD-Q5_K_M` (17.9 GiB) on GPU 1 alone at 262,144 tokens, with images and drafting. To fit, it uses the 4-bit image projector (Unsloth's `mmproj` Q4_K_M), ggml-org's Q4_0 drafter, micro-batch 256 and at most 2,048 tokens an image. b13494, GPU 1 undervolted as usual.

- **It holds a full prompt.** 255,734 tokens with a 3840 x 2160 picture took 323 s; it found the code in the text and the one in the picture, with 391 MiB of GPU 1 free at the lowest.
- **Images still read well at 2,048 tokens:** 23 of 24 codes in a 1080p screenshot, the same as at 4,096. Video works too: in a made-up 12 s clip it placed both colored squares at the right times.
- **About 14% slower than Q4** (three interleaved rounds, 1,200-token replies, medians, tok/s):

  | | Code | Bug hunt | Prose | 55k-token question | Reading that prompt | Lowest free on GPU 1 |
  |---|---|---|---|---|---|---|
  | `muse-glimmer-1.5-q4`, 327,680 | 81.7 | 69.8 | 61.9 | 74.4 | 1,311 | 1,251 MiB |
  | `muse-glimmer-1.5-q5`, 262,144 | 66.1 | 57.7 | 54.8 | 66.8 | 1,171 | 501 MiB |

- **A picture reader that does not fit fails silently.** It reserves its compute memory at the load, 1,434 MiB at 4,096 tokens an image and 613 MiB at 2,048. When that fails the model still loads, and every picture gets an HTTP 500. After changing the context or the image limit, look for `cudaMalloc failed` in the load log or send one picture.
- **Q6 fits only without the drafter and without images.** AtomicChat's `Q6_K` (21.3 GiB) at 262,144 text-only leaves 888 MiB and decodes at ~32 tok/s, half of Q5's speed (one round). With the drafter, text-only, 32,768 tokens leave 775 MiB. Unsloth's only Q6, `UD-Q6_K_XL`, is 24.4 GiB, more than the card.
- **`UD-Q5_K_L`** (18.4 GiB) loads at 327,680 with the projector on the CPU, but there one 4K picture took 310 s. It was not run with the smaller projector, drafter and limits above; it is 548 MiB larger than `UD-Q5_K_M`, which has 391 MiB to spare, so it would need a shorter context.
- Whether Q5 answers better than Q4 was not tested; on the hard coding set above Q4 and Q8 were level.

Runner and results: `logs\glimmer-1.5-q5-20261221\`.

#### Asking about a video

```powershell
python ask-video.py recording.mp4 "What goes wrong, and at what time?"
python ask-video.py recording.mp4 "Does the door clip the wall?" --start 1:20 --length 5 --slow 8
```

[ask-video.py](./ask-video.py) sends a clip to `muse-glimmer-1.5-q4` (`--model muse-glimmer-1.5-q5` or `-q8` for the others) and prints the answer with times in the original recording. The router loads the model if it has to, which unloads whatever Strata holds. `--start`, `--length`, `--slow` and `--width` need `ffmpeg`.

- **The model sees about one frame a second**, whatever llama.cpp's `video-fps` says (2, 4, 8 and 16 all gave the same token count). For anything quicker, send a few seconds with `--slow 8`: it then sees about eight frames for each second of the original. A shape that appears at 7.0 s was placed between 6.86 and 7.0 that way.
- **A second of video costs about 260 tokens**, so 320k holds roughly 20 minutes (an estimate; the longest clip tried was 73 s, 19,143 tokens, answered in 94 s).
- It is good at what appears, what text says and when; check its claims about small movements yourself.

### Swift 1.5 27B against Unsloth 3.1 UD-Q5_K_XL (measured 2026-12-17)

Unsloth re-uploaded its Qwen3.8-27B files as "Dynamic 3.1" under the same names. `Qwen3.8-27B-UD-Q5_K_XL.gguf` was replaced with that version on 2026-12-17 (Hugging Face commit `4af51b3542f775b0a8e4b310bfb3f17e01c306c9`, 20,976,962,464 bytes, SHA-256 matched) and the old file deleted, with no old-against-new comparison. The presets `qwen3.8-27b`, `qwen3.8-27b-dflash2` and `qwen3.8-27b-nopreserve` use it: each passed `test-tool-calls.ps1` 3/3, loaded without `retrying without pipeline` and without a spill (highest card 20,874 MiB), and the file still carries the built-in MTP drafter.

It was then compared with Swift 1.5 (ukisai's Q5_K_M, 20.92 GB) at the same size and with the same DFlash2 drafter, so only the weights differ: `swift-qwen3.8-27b-dflash2` against `qwen3.8-27b-dflash2`, b12977, both GPUs, 262k context, both cards undervolted (1680 / 1650 MHz at 850 mV). Three rounds of `bench-thinking.ps1 -Arms off -Effort xhigh` (30 MATH and 20 HumanEval tasks, 32,768-token cap), alternating which arm went first. The speeds are `bench-depth.ps1`, thinking off, one load per arm and the median of 3 runs per cell.

| | Solved, math / code | Wall s per task, median | Wall s per 50-task round, median (range) | Thinking tokens, median | Net t/s, code 2k / 52k / 128k | Net t/s, essay 2k / 52k / 128k | Tool calls |
|---|---|---|---|---|---|---|---|
| Swift 1.5 Q5_K_M | 88/90, 59/60 | 7.3 | 1,532 (1,242-1,766) | 342 | 91 / 77 / 59 | 60 / 48 / 37 | 3/3 |
| Unsloth 3.1 UD-Q5_K_XL | 90/90, 57/60 | 10.6 | 2,594 (2,558-2,805) | 471 | 89 / 71 / 55 | 57 / 48 / 36 | 3/3 |

- **Swift finishes the 50 tasks 1.7x sooner** and solved as many (147 of 150 each). On the 47 tasks both arms solved in every round, Swift took a median 0.76x the time (2.0 s less per task, 16.8 s less on average) and was faster on 45; their summed time was 1,172 s against 1,961 s per round.
- **The gain is shorter thinking, not speed.** Swift's median was 847 thinking tokens against 1,745 on math and 234 against 339 on code. Its tok/s lead is 3-8% on code and 0-6% on prose, from a single load per arm.
- **Failures.** Unsloth 3.1 failed one task, HumanEval/32, in all three rounds: it thought until the 32,768-token cap (about 500 s) and gave no answer. Swift solved it in two rounds of three. Swift's two math failures were wrong answers on two different problems, each solved in the other two rounds.
- `swift-qwen3.8-27b-dflash2` stays Pi's default. Logs: `logs\bench-thinking-20261217-{0354,0544,0610}` (Swift), `-{0416,0500,0641}` (Unsloth), `logs\bench-depth-20261217-0336`, `logs\conv-cache\q5-index.txt`.

## Strata: Qwen3.8-Flash-Next (125B MoE)

[Strata](https://github.com/Niko1221/Strata) is a separate engine, installed in `F:\AI\strata` (model files in `F:\AI\Strata-data`). This section covers Qwen3.8-Flash-Next and its variants (the Coder, Swift 1.5, and Unsloth's 4-bit builds); Strata also runs [Qwen4-35B-A3B](#qwen4-35b-a3b-on-strata-measured-2026-12-04-and-2026-12-05) with an engine of its own ([Inkling 2 Mini](#inkling-2-mini-on-strata-measured-2026-11-24) did too, until 2026-12-05). It caches the busiest experts on both GPUs and keeps the rest in RAM (Swift and IQ3_XXS hold every other expert there; UD-Q4_K_XL holds a 36 GiB budget and reads the coldest from the SSD). The router can't host it, because every router model is a `llama-server` child, so Strata runs as its own server on `http://127.0.0.1:8411`.

**Start it** from the tray (**Start Strata** lists every installed size; once Strata runs, the same menu is **Strata model**: it marks the running size, loads an unloaded model now, and restarts Strata with another size), or run `F:\AI\llama-serve\start-strata.ps1` (Swift by default; `-Model iq3_xxs` or `-Model unsloth-ud-q4_k_xl` for the others, `-Model iq3_xxs-gpu0room` for [IQ3_XXS with about 4.5 GB of GPU 0 left free](#flash-next-iq3_xxs-with-room-on-gpu-0-measured-2026-12-14)). It is not started at login, because loading locks 17-36 GiB of RAM and can make the PC unresponsive for up to a minute (UD-Q4_K_XL leaves ~4 GB free, so the tray warns when the memory saver is off). Once started, it keeps its model loaded until it is stopped or unloaded (idle unload is off; `StrataIdleMinutes` in `tray-settings.json` sets one), and a request to an unloaded model loads it again (about 1.5-2 minutes for Swift and IQ3_XXS, ~70 s for UD-Q4_K_XL). **In Pi** it is `swift-1.5-iq3_s`, `qwen3.8-flash-next-iq3_xxs` or `qwen3.8-flash-next-unsloth-ud-q4_k_xl` under the `strata` provider (`~\.pi\agent\models.json`); Strata answers with whichever size is loaded, except that a `qwen3.8-flash-next-*` name other than the loaded size's gets a `model_not_found` error (Strata's own check since 2026-11-23); `swift-1.5-iq3_s` and the Qwen4 id reach whatever is loaded. Flash-Next's thinking levels are off / low / medium / high. Strata sends `high` to the model as `xhigh`, because Qwen3.8's template has no `high` level; `xhigh` is also the default (`F:\AI\strata\terminal\serve\frontend.py`). Qwen4's are off / low / high / xhigh (`medium` is sent as `high`; `serve\qwen4_dialect.py`), so its configs default to `xhigh` and Pi's Qwen4 entry, Hermes and opencode offer it; on Flash-Next a request for `xhigh` is the same level as `high`. **In Hermes** it is the `strata` provider (`hermes --provider strata`). Its first turn takes ~20 s, because Hermes sends a ~32k-token system prompt.

**Only one of the two holds the GPUs at a time:**

- Before Strata loads its model, it unloads the router's model (`before_load` in `F:\AI\strata\terminal\strata-<size>.json`, which runs `unload-router-model.ps1`).
- The router has no such hook. When the router starts loading a model while Strata's is loaded, the tray unloads Strata on its next poll (every 2 s), and loading a model from the tray menu unloads Strata first. This needs the tray running. On 2026-10-04 all 3 switches each way worked, with no out-of-memory errors in the router log.

Swift 1.5 IQ3_S, IQ3_XXS and Unsloth's UD-Q4_K_XL are installed, and the tray has a start item for each. Unsloth 3.1 UD-IQ3_XXS was installed for a comparison and deleted on 2026-11-16 (Swift won); see [Swift 1.5 IQ3_S against Unsloth 3.1 UD-IQ3_XXS](#swift-15-iq3_s-against-unsloth-31-ud-iq3_xxs-measured-2026-11-13). **Swift 1.5 IQ3_S is the default since 2026-11-01**; the reasons and the numbers for all three are in [Swift 1.5, resident experts and UD-Q4_K_XL](#swift-15-resident-experts-and-ud-q4_k_xl-measured-2026-11-01). IQ2_XS was deleted on 2026-11-01 to free disk space; its numbers below are kept for comparison. IQ3_XXS was the default from 2026-10-19 (its quantizer rates it ~99% of BF16, against ~96% for IQ2_XS). Newer numbers for IQ3_XXS and IQ2_XS are in [Engine 0.1.45](#engine-0145-iq3_xxs-against-iq2_xs-measured-2026-10-19) and, for the installed engine, [Engine 0.1.59](#engine-0159-strata-0213-measured-2026-11-13). Measured 2026-10-04 and 05 (both GPUs, 262k context, images on):

| Check | IQ2_XS | IQ3_XXS |
|---|---|---|
| Code reply (`bench-depth.ps1`, 2k / 52k / 128k context) | 133 / 130 / 117 t/s net; `qwen3.8-27b-dflash2` gets 72 / 63 / 50 | 130 / 120 / 109 t/s |
| Essay reply, same depths | 100 / 93 / 82 t/s net; `qwen3.8-27b-dflash2` gets 46 / 38 / 31 | 92 / 89 / 83 t/s |
| Reading a long prompt | ~3,100-3,200 t/s on new tokens at 52k-128k; ~1,000 t/s on a 2k prompt | ~2,800-2,950 t/s at 52k-128k; ~830-900 t/s on a 2k prompt |
| Experts cached on the GPUs | 93% | 76% |
| Start or reload | 45-50 s; 22.0 / 20.6 GB VRAM, ~39 GB RAM in use, 81 GB committed | ~90 s first start, ~48 s reload; 22.6 / 23.5 GB VRAM, 38-43 GB RAM in use, 88-90 GB committed |
| Free RAM while serving | ~4.6 GB (median) | ~1.8 GB (median); 32 MB at the low point of the first start |
| Tool calls (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`) | 3/3 | 3/3 |
| Image | read "7319" and its color correctly | not tested |

The first IQ3_XXS start of the night, with VS Code and the usual background apps open, decoded at only 15-45 t/s for about 20 minutes while Windows paged memory out (`logs\bench-depth-20261004-2324.txt`). The IQ3_XXS speeds above are from a second run straight after it. A reload right after an unload ran at full speed from its first reply.

Thinking, from `bench-thinking.ps1 -Arms off -Effort medium` (20 HumanEval and 30 MATH tasks, 32,768-token cap):

| | IQ2_XS | IQ3_XXS | `qwen3.8-27b-dflash2` |
|---|---|---|---|
| Code passed | 19/20 | 20/20 | 20/20 |
| Code thinking tokens, median / mean | 346 / 453 | 429 / 435 | 418 / 512 |
| Math passed | 29/30 | 29/30 | 30/30 |
| Math thinking tokens, median / mean | 982 / 3,980 | 654 / 3,718 | 896 / 3,867 |
| Wall time, code + math | 1.8 + 18.0 min | 1.9 + 17.6 min | 3.1 + 34.6 min |

These sets are near the ceiling, so equal scores only show that nothing broke, not that the sizes are equally good. Each size's math miss was one task that thought until the cap (IQ3_XXS on algebra/686, IQ2_XS on precalculus/989). Run twice more, the same task was right both times, so neither failure repeats. Per task, the two sizes think about the same amount (IQ3_XXS / IQ2_XS median ratio 0.99 over 48 tasks).

**On 2026-10-04 IQ2_XS stayed the default.** IQ3_XXS scored the same here and was 3-8% slower, and it left under 2 GB of RAM free, so it could page and slow down when other apps held memory, as on its first start. With engine 0.1.45 and a fixed page file it leaves more room, and it became the default on 2026-10-19 (see [Engine 0.1.45](#engine-0145-iq3_xxs-against-iq2_xs-measured-2026-10-19)).

### Engine 0.1.44.1 (measured 2026-10-18)

The table above is from the older 0.1.39 engine. After the update to 0.1.44.1 (2026-10-16), the installed IQ2_XS config decoded at 52 t/s on code at every depth. The engine's auto layer split had left the desktop card (Strata's CUDA1) with 160 MiB of VRAM free, and its start log said so (`CUDA1: 160 MiB of VRAM free with everything loaded - LOW`; under WDDM a full card pages). The IQ2_XS config now carries two more flags in `args`, `--vram-reserve-later-mib 1308` (the value that log line suggested) and `--pipeline-windows 2`.

Both GPUs, 262k context, images on, `bench-depth.ps1` (5 measured runs per cell, thinking off), memory saver on, ~4 GB RAM free. Four configs, three rounds each, interleaved (12 `bench-depth.ps1` runs), with a Strata restart before every config in every round. Median net t/s over the three rounds:

| Config | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (2k / 52k / 128k) |
|---|---|---|---|
| A: as installed | 52 / 52 / 51 | 44 / 43 / 43 | 830 / 1,510 / 1,530 |
| B: A + `--vram-reserve-later-mib 1308` | 170 / 158 / 152 | 124 / 114 / 107 | 1,250 / 3,620 / 3,570 |
| C: B without `--remote-expert-opt` | 171 / 160 / 148 | 123 / 114 / 108 | 1,260 / 3,610 / 3,580 |
| D: B + `--pipeline-windows 2` (now installed) | 188 / 168 / 162 | 125 / 114 / 107 | 1,260 / 3,600 / 3,570 |

- **A to B is the fix**: 3.0-3.3x on code and 2.5-2.8x on prose. VRAM in use went from 23,988 / 21,217 MiB to 23,560 / 22,015 MiB (GPU 0 / GPU 1).
- **B and C are the same config**: `--remote-expert-opt` does nothing on a plain layer split, as upstream's docs say. The 1-3% gaps between them are the run-to-run noise.
- **D beats B on code only**: +11% / +6% / +7%. The slowest D round beat the fastest B round at every depth (180 vs 174, 167 vs 159, 161 vs 153). Prose and prompt reading are unchanged. Draft acceptance on code fell from ~0.80 to ~0.73 and decode still rose.
- **Compared with 2026-10-04** (133 / 130 / 117 code, 100 / 93 / 82 essay, ~3,100-3,200 prompt t/s at 52k-128k), D is 41% / 29% / 38% faster on code and 25% / 23% / 30% on prose (from the table's rounded values), on a newer engine and a different system state, so this is not one variable.
- Tool calls on D: 5/5 (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`). On 2k and 30k prompts, D decodes 184 / 167 on code and 125 / 116 on prose (one round).
- Not done: IQ3_XXS on 0.1.44.1 (its config has neither flag and probably needs the reserve too), and `--adapt-async 1`.
- Every start logs `Windows commit: 0.3-1.3 GiB left of a 118 GiB limit` with a warning that Strata can exit with no message at the limit (upstream #1607). The engine started 14 times that day and none of those runs died at the limit. Two more launches never reached the engine (the log has no engine-start line; see the restart note in [AGENTS.md](./AGENTS.md#strata-state-and-updating-it)), so they say nothing about the limit either way.

### Engine 0.1.45: IQ3_XXS against IQ2_XS (measured 2026-10-19)

Both GPUs, 262k context, images on, `bench-depth.ps1` (5 measured runs per cell, thinking off), memory saver on. Three rounds, sizes interleaved and the order swapped each round, a Strata restart before every run. IQ3_XXS now carries the IQ2_XS fixes (`--vram-reserve-later-mib 1310`, `--pipeline-windows 2`); its start log asked for 1310, the same as IQ2_XS. Median net t/s over the rounds:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (2k / 52k / 128k, code) | Free RAM while serving, median (min) |
|---|---|---|---|---|
| IQ2_XS | 161 / 153 / 146 | 116 / 107 / 101 | 1,270 / 3,600 / 3,570 | 6.3-7.1 GB (5.5) |
| IQ3_XXS | 139 / 136 / 128 | 105 / 99 / 96 | 1,020 / 3,110 / 3,270 | 2.5-4.1 GB (1.1) |
| IQ3_XXS on 2026-10-04 (engine 0.1.39, neither flag) | 130 / 120 / 109 | 92 / 89 / 83 | | ~1.8 GB |

- **IQ3_XXS is 7-17% faster than on 2026-10-04** and 11-14% slower than IQ2_XS on code (5-10% on prose). Both sizes stay above 95 t/s at 128k.
- In these runs IQ3_XXS's start log still warned "only 404-546 MiB of VRAM free at the start of this request" on the desktop card. `--vram-reserve-mib` went from 700 to 1344, the value the log suggested. One more round with it decoded the same (140 / 135 / 130 code, 105 / 100 / 97 essay), with 1,258 MiB free at load and no warning. Tool calls 3/3.
- **IQ2_XS is slower than on 2026-10-18** (161 vs ~186 code at 2k, same config, same VRAM split, draft acceptance 0.71-0.76 vs 0.69-0.73). The engine went 0.1.44.1 -> 0.1.45 in between; the day's system state differs too, so the cause is not isolated. 0.1.44.1 is in `F:\AI\strata\engine\.previous`.
- **Windows commit is the real limit, not RAM.** Every run of both sizes had 0.2-0.5 GB of commit headroom at its low point, with the system-managed page file growing the limit to 129-135 GB. No engine died. The start log keeps warning about upstream #1607 (exit at the limit with no message).
- **Recheck with a fixed page file** (C:, 64-96 GB, set the same day). One IQ3_XXS start, memory saver off with the day's apps open: the start log said `Windows commit: 27.0 GiB left of a 127.8 GiB limit` and gave no warning; 1,258 MiB of VRAM free, 901 MiB on the desktop card. Sampled every 2 s through a tool-call test (3/3) and a 128k `bench-depth.ps1` run (2 measured runs: 120 code, 88 essay t/s, one round, so an estimate): free RAM 8.7 GB at the low point, commit headroom 24.7 GB at the low point.

**IQ3_XXS is the default from 2026-10-19.** It is the more accurate size, it stays above 95 t/s at 128k in the interleaved runs, and with the fixed page file the commit limit is no longer close. IQ2_XS stayed in the tray for when speed or free RAM mattered more, until it was deleted on 2026-11-01.

### Engine 0.1.55 (Strata 0.2.9, measured 2026-11-01)

`UPDATE.bat` took the install from engine 0.1.45 (code at 0.2.0-beta) to engine 0.1.55 (code at v0.2.9) on 2026-11-01. It fetched the engine from Strata's signed update feed with no workaround, and both `strata-*.json` files and both `run-*.bat` files came through byte-identical. 0.1.45 is in `F:\AI\strata\engine\.previous`.

Both GPUs, 262k context, images on, `bench-depth.ps1` (5 measured runs per cell, thinking off), memory saver off (about 48 GB of RAM free before the first start). Three rounds per arm, arms interleaved with the order rotated each round, a Strata restart before every run. The 0.1.45 rows were run the same night just before the update, because that night's system state was slower than 2026-10-19's (IQ3_XXS code at 2k: 131 against 139). Median net t/s over the rounds:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code, 2k / 52k / 128k) | Free RAM while serving, median (min) |
|---|---|---|---|---|
| IQ3_XXS, 0.1.45 | 131 / 121 / 118 | 95 / 89 / 85 | 980 / 2,950 / 3,100 | 5.3-7.7 GB (4.9) |
| IQ3_XXS, 0.1.55 | 144 / 127 / 135 | 106 / 98 / 100 | 920 / 3,000 / 3,100 | 5.9-6.0 GB (5.4) |
| IQ3_XXS, 0.1.55 without `--pipeline-windows 2` (installed) | 143 / 131 / 134 | 108 / 99 / 100 | 930 / 3,020 / 3,130 | 6.0-6.1 GB (5.5) |
| IQ2_XS, 0.1.45 | 142 / 133 / 127 | 102 / 94 / 91 | 1,200 / 3,430 / 3,400 | 11.0-11.4 GB (10.7) |
| IQ2_XS, 0.1.55 | 149 / 142 / 126 | 114 / 103 / 94 | 1,150 / 3,450 / 3,400 | 6.9-7.0 GB (6.4) |
| IQ2_XS, 0.1.55 without `--pipeline-windows 2` (installed) | 159 / 142 / 126 | 114 / 105 / 94 | 1,140 / 3,430 / 3,400 | 6.7-6.8 GB (6.0) |

- **Decode is 12-16% faster on 0.1.55** on both sizes and both kinds (IQ3_XXS code decode 132 / 123 / 119 -> 149 / 141 / 138). The new engine and the new code came together, so this is not one variable. The likeliest source (not isolated) is the RTX 30 decode table that 0.2.0 turned on by default (the start log lists its 9 switches; `STRATA_SM86_PERF=0` turns them off).
- **Net t/s gains less at 52k and 128k than decode does**, because the engine now keeps a conversation cache by default (next bullet).
- **The conversation cache costs 0.4-1 s per long reply.** 0.1.55 sizes a cache in RAM from what is free at start (2,048 MiB on IQ3_XXS, 3,584 MiB on IQ2_XS) and copies each conversation into it after the reply: ~0.4-0.5 s at 52k, and on IQ2_XS ~1 s at 128k (IQ3_XXS skips the copy at 128k because the snapshot exceeds its budget). That is why IQ2_XS lost 4 GB of free RAM. It pays off when requests alternate between conversations (sub-agents, two clients): a parked 52k conversation comes back without re-reading ~17 s of prompt. A separate A/B the same night, three interleaved rounds at 52k and 128k with `--pipeline-windows 2` still set, ran `--conversation-cache-mib 0` against the default:

  | | Code 52k / 128k | Essay 52k / 128k | Free RAM, median |
  |---|---|---|---|
  | IQ3_XXS, cache on (default) | 129 / 135 | 98 / 99 | 5.6 GB |
  | IQ3_XXS, `--conversation-cache-mib 0` | 143 / 136 | 103 / 98 | 7.2 GB |
  | IQ2_XS, cache on (default) | 141 / 126 | 104 / 93 | 6.8 GB |
  | IQ2_XS, `--conversation-cache-mib 0` | 149 / 144 | 110 / 105 | 9.7 GB |

  Both configs carried `--conversation-cache-mib 0` from 2026-11-01, for one conversation at a time. Later engines no longer copy after each reply, and the cache is on again since 2026-12-17 ([below](#conversation-cache-back-on-measured-2026-12-17)).
- **`--pipeline-windows 2` no longer helps and was removed from both configs on 2026-11-01.** On 0.1.44.1 it added 6-11% on code; on 0.1.55 IQ3_XXS is within 3% either way, and IQ2_XS is 6% faster without it on 2k code (159 against 149, every round) and the same elsewhere. The 0.1.55 start log notes that the draft layer sits on the last card here, and that in that arrangement the pipeline lost to the serial loop on 2x R9700 before 0.1.44. Without it the expert cache gains 188 slots.
- **Cold prompt reading did not change.** 0.2.7's layer-major prefill (upstream's 32K-prompt first token went from 141.8 to 27.7 s on 2x A4000) never runs here: every long prompt logs `layer-major off for this prompt: no VRAM for a super-chunk (1100 MiB free)`. It saves expert reads from RAM, and on this PC ~99% of routed experts are already in the GPU caches, so the expected gain is small anyway.
- **GPU roles are as before.** The launcher logs `cards in stage order: GPU 1, then GPU 0`: the headless card runs layers 0-22, and the desktop card runs layers 23-47, the head and the draft layer. With everything loaded the start log reports 1,172 MiB of VRAM free and 758 MiB on the desktop card (installed config), with no LOW warning, so the reserves set on 2026-10-19 still fit.
- Tool calls 3/3 on both sizes (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`), and 3/3 again on IQ3_XXS without `--pipeline-windows 2`. No engine died. Windows commit headroom stayed at 16.9 GB or more (fixed page file), and the start log reports `Windows commit: 22.8-23.3 GiB left of a 127.8 GiB limit`.

### Unsloth UD-Q4_K_XL, quick check (2026-11-01)

Unsloth's 4-bit file of the same model: 71.7 GiB of experts against IQ3_XXS's 43 GB, and the same top token as Q8_0 93.1% of the time against 84.5% for IQ3_XXS (Strata's `docs\QUANTS.md`, measured upstream on AMD). It runs on this PC on both GPUs: the GPU caches hold 9,867 experts (~29 GiB, about 97% of the routed mass by the profile), a 36 GiB RAM budget the next hottest, and the last ~6 GiB come from the NVMe drive. Start: `.\start-strata.ps1 -Model unsloth-ud-q4_k_xl`, loaded in ~56 s.

Engine 0.1.55, both GPUs, 262k context, images on, conversation cache off, memory saver off. `bench-depth.ps1` with 1 warm and 3 measured runs per cell, one round, no interleaving, so treat the numbers as a first reading. IQ3_XXS figures are the median rows from the 0.1.55 table above, without `--pipeline-windows 2` (at 52k, the cache-off arm of the A/B):

| | Code 2k / 52k, net t/s | Essay 2k / 52k, net t/s | Cold prompt read, t/s (code, 2k / 52k) |
|---|---|---|---|
| IQ3_XXS | 143 / 143 | 108 / 103 | 930 / 3,020 |
| UD-Q4_K_XL | 53 / 53 | 57 / 58 | 190 / 910 |

- About 2.7x slower on code and 1.8-1.9x on prose; prompts read 3-5x slower. Draft acceptance is about the same as IQ3_XXS's, so the gap comes from where the experts sit: 97.6% of decode lookups hit the GPU caches (IQ3_XXS: 99.7%), and each reply reads a few thousand experts from the file.
- The start log warns that the prompt path's borrowed cache slots have no RAM copy, so their experts stream from the SSD on every prompt chunk. That explains the slow 2k prompt read.
- Free RAM while serving: ~3 GB (36 GiB budget locked). Windows commit headroom 18.4 GiB. SonarLint (two Java processes, ~2.7 GB working set when checked afterward) was running, so without it expect a few GB more.
- Tool calls 3/3 (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`).
- The desktop card first started with 0 MiB free (LOW); `--vram-reserve-mib 1344` plus `--vram-reserve-later-mib 1728` left 759 MiB free on it and 1,148 MiB on the other.

### Swift 1.5, resident experts and UD-Q4_K_XL (measured 2026-11-01)

Four arms on engine 0.1.55, both GPUs, 262k context, images on, conversation cache off, memory saver off with the usual apps closed and SonarLint off. `bench-depth.ps1` with 1 warm and 3 measured runs per cell, thinking off; three rounds with the arm order rotated, a Strata restart before every run (12 runs, 9 measured replies per cell). Free RAM was sampled every 10 s during each run. Median net t/s over all 9:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code, 2k / 52k / 128k) | Free RAM while serving, median (min) | Load |
|---|---|---|---|---|---|
| IQ3_XXS, full RAM copy (installed until 2026-11-01) | 146 / 140 / 138 | 107 / 102 / 99 | 1,000 / 3,030 / 3,180 | 7.4-7.6 GB (6.9) | 40-47 s |
| IQ3_XXS, `--resident-experts` (installed) | 142 / 135 / 135 | 106 / 103 / 98 | 1,160 / 3,500 / 3,580 | 27.8-28.6 GB (27.4) | 110-112 s |
| Swift 1.5 IQ3_S, `--resident-experts` (default) | 130 / 125 / 125 | 93 / 91 / 90 | 630 / 1,270 / 1,650 | 21.1-22.1 GB (20.7) | 86-117 s |
| UD-Q4_K_XL, 36 GiB RAM budget | 60 / 62 / 61 | 62 / 61 / 60 | 210 / 980 / 1,070 | 4.2-4.4 GB (4.0) | 67-70 s |

- **`--resident-experts` frees ~21 GB of RAM on IQ3_XXS at no decode cost.** The full copy keeps all 40 GiB of experts in RAM although the GPU caches already hold ~30 GiB of them; resident mode keeps only the other 17.05 GiB, all of it pinned (the full copy pins only 8 GiB under WDDM on a split). Decode is within 1-4% (inside the run-to-run spread), prompt reads are 12-16% faster, and a load takes ~110 s instead of ~45 s. Both configs carry it since 2026-11-01.
  - *Why the full copy bought nothing.* Decode reads the GPU's copy of a cached expert, so the RAM copy of those ~30 GiB sat idle. Its one use is that an expert the adaptive tier drops from a GPU is still in RAM; in resident mode the two swap places instead (the dropped one is copied back over PCIe into the incoming one's slot), which did not show in decode. The full copy was also worse for prompts: its start log said `locked 33352 MiB via working-set minimum + VirtualLock; cudaHostRegister limited to 8 GiB by the engine (multi-GPU under WDDM ...)`, so only 8 GiB of it could reach the GPU directly, while resident mode's copy is all `page-locked and mapped`.
  - *Windows could not take it back either.* `VirtualLock` and CUDA page-locking both keep pages in RAM; under pressure Windows pages out other programs instead, and Strata has no release-and-reload path for a locked copy. Only file-mapped experts (`--mmap-experts`, which a RAM budget uses for its cold tail) can be dropped by the OS and re-read from the SSD. The RAM comes back when the model unloads (idle unload, the tray, `stop-strata.ps1`).
  - *Why UD-Q4_K_XL could not gain the same.* Its RAM budget mode never kept a duplicate: the start log says `RAM budget 36.00 GiB: 12339 of the 43.37 GiB of experts the GPU cache does not hold`. Its experts are about twice the size (~3.0 MiB each in VRAM against ~1.5 for IQ3_XXS and ~1.8 for Swift), so the same ~28-30 GiB of GPU cache holds half as many, and 43 GiB is left for RAM against 17 and 23. Levers, none measured: a smaller `--resident-budget-gib` (each GiB less is a GiB more read from the SSD), or UD-IQ4_XS (55.4 GiB of experts, ~26 GiB left for RAM; an estimate, not installed).
- **Swift 1.5 IQ3_S** (84 GB, a fine-tune with shorter thinking) needs resident mode: setup warned that IQ3_S with a full copy needs ~78 GB of RAM at this context. Against IQ3_XXS in the same mode it decodes 7-9% slower on code and 8-12% on prose, because IQ3_S experts are larger (8,436 cache slots against 10,719) and its decode hit rate is 95-97% against ~99%. The GPU caches are pre-filled from `expert-profile.bin`, which was built on the original model, not Swift.
- **Swift reads prompts at a third to a half of IQ3_XXS's speed** (36-54%; a 128k prompt takes ~78 s instead of ~36 s). Its start log says `page-locking refused (out of memory)`: the 24.59 GiB RAM copy is locked with `VirtualLock` but not pinned, and IQ3_XXS's 17 GiB copy is pinned. Unpinned copies to the GPUs are slower. `STRATA_PF_FUSED=1` (installed since 2026-11-02) makes the copy pin and reads prompts 9-22% faster; see [Swift 1.5 CPU and kernel switches](#swift-15-cpu-and-kernel-switches-measured-2026-11-02).
- Thinking was off, so this bench does not show Swift's shorter thinking; it measures only speed per token. Quality was not compared here. Upstream's `docs\QUANTS.md` puts ISTA's IQ3_S at 87.7% same top token as Q8_0 against 84.5% for IQ3_XXS; no number for Swift.
- **UD-Q4_K_XL** confirms the quick check: ~60 t/s at every depth, about 2.3x slower than IQ3_XXS on code and 1.7x on prose, with ~4 GB of RAM free.
- Every arm passed tool calls 3/3 at its first start (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8411`), no run had an error, and no start log reported LOW VRAM. VRAM with everything loaded was ~23.5 / 22.6 GiB on every arm.
- With the cache off, net t/s now tracks decode at 52k and 128k (IQ3_XXS code: 140 net against 142 decode at 52k), and the start logs have no conversation-cache line.

**Swift 1.5 IQ3_S is the default from 2026-11-01** (Paul's choice for its shorter thinking). It holds 125 t/s on code and 90 on prose at 128k with 21 GB of RAM free. IQ3_XXS stays in the tray for long prompts and the most speed, and UD-Q4_K_XL for the most accurate quant.

To change size, context or GPUs, run `F:\AI\strata\START-HERE.bat` (`SETUP.bat` until 0.2.20). Up to 0.2.0 setup rewrote `strata-*.json` and dropped what had been added by hand. The 0.2.9 setup code keeps every key it does not write (`idle_unload_s`, `before_load`, `sampling`) and carries hand-added `args` flags into a `user_args` list; that is from reading upstream `setup.py`, not yet seen on this PC. After a setup run, check that those keys and flags are still there: `--vram-reserve-mib`, `--vram-reserve-later-mib` and `--conversation-cache-mib 0` on every size, plus `--resident-experts` on IQ3_XXS and Swift, `--adapt-async 1` and `--prefill 2048` on UD-Q4_K_XL, and on Swift `--adapt-async 1`, `--prompt-cache-spread`, the `env` key `STRATA_PF_FUSED` and the `expert_profile_save` key (values in [AGENTS.md](./AGENTS.md#strata-state-and-updating-it)).

### Swift 1.5 CPU and kernel switches (measured 2026-11-02)

Four switches from `F:\AI\strata\docs\DETAILS.md`, tried on Swift 1.5 IQ3_S with engine 0.1.55, both GPUs, 262k context, images on, `--resident-experts`, conversation cache off, memory saver off, Firefox closed. `bench-depth.ps1` with 1 warm and 3 measured runs per cell, thinking off; three rounds with the arm order rotated and a Strata restart before every run. Two benches: the first set four arms against each other, the second set `STRATA_PF_FUSED=1` against the first bench's winner. Median net t/s over all 9 measured replies per cell:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code, 2k / 52k / 128k) |
|---|---|---|---|
| Baseline (installed until 2026-11-02) | 127 / 126 / 123 | 90 / 92 / 87 | 660 / 1,280 / 1,640 |
| `--pool-affinity p-cores` | 109 / 105 / 102 | 83 / 84 / 80 | 660 / 1,280 / 1,650 |
| `--host-core last` | 127 / 124 / 128 | 89 / 91 / 87 | 670 / 1,280 / 1,640 |
| `--adapt-async 1` | 137 / 136 / 131 | 91 / 93 / 89 | 660 / 1,290 / 1,650 |
| `--adapt-async 1`, second bench | 137 / 126 / 131 | 92 / 91 / 88 | 640 / 1,280 / 1,630 |
| `--adapt-async 1` + `STRATA_PF_FUSED=1` (installed) | 131 / 128 / 131 | 90 / 90 / 88 | 780 / 1,390 / 1,800 |

- **`--adapt-async 1` adds 6-9% on code** and 1-2% on prose; prompt reads are unchanged. The start log says `adaptive tier asynchronous (--adapt-async 1): up to 96 swaps per round, a round every 4 windows`. It is not bit-exact from run to run, which does not matter at temperature 1.0.
- **`STRATA_PF_FUSED=1` reads prompts 9-22% faster** (code 2k 642 -> 781 t/s, 128k 1,633 -> 1,796; prose 11-20%) at the same decode speed, within the spread except 2k code (131 against 137, ranges overlap). It also changes the RAM copy: 23.15 GiB, and Windows page-locks all of it (`page-locked and mapped`, in 28-30 s), where every start without it logged `page-locking refused (out of memory)` for the 24.59 GiB copy. That is probably most of the prompt gain. It changes rounding; tool calls passed 3/3.
- **`--pool-affinity p-cores` is 10-17% slower here.** On the i5-12600K it leaves 5 pool workers on the P-cores, against 9 by default on P- and E-cores together. Upstream's gain (148 -> 188 tok/s) was on a 13700K with 8 E-cores.
- **`--host-core last` does nothing here.** The start log still puts the host thread on logical processor 0, and the numbers are within the spread.
- The run-to-run spread is wide: the same `--adapt-async 1` arm gave 136 and then 126 on 52k code. Each arm's own 9 replies spanned 10-20 t/s.
- No run had an error and no start log reported LOW VRAM. Free RAM while serving was 21-24 GB on every arm, and loads took 116-137 s.

The installed Swift config carries `--adapt-async 1` in `args` and `"env": {"STRATA_PF_FUSED": "1"}` since 2026-11-02. With both, the desktop card has 709 MiB free with everything loaded. On IQ3_XXS they do not help; on UD-Q4_K_XL `--adapt-async 1` helps most (both in the sections below).

Two more Swift extras went in on 2026-11-02, checked by a start (both reach the engine command line, no LOW, 560-568 MiB free on the desktop card, tool calls 3/3) but not benched, since a bench does not show either:

- `--prompt-cache-spread` in `args`: when the cache drops a checkpoint it drops the one that leaves the smallest gap, so an agent that rewrites its history a few turns back resumes near the edit instead of at the system prompt. Upstream (Pi on a layer split): 10.2 s against 40.0 s for an 82k conversation. Same RAM.
- `"expert_profile_save": "expert-profile-swift-learned.bin"`: the engine saves what its GPU cache learned to `F:\AI\strata\expert-profile-swift-learned.bin` (196 KB) on a clean exit and every 10 minutes between requests, and the next start pre-fills from it instead of the profile built on the original model. A clean exit is an unload (tray, idle unload, or `stop-strata.ps1`, which now tries an unload before it kills the server); a bare kill skips the save, and so does a stop while a reply is still running after 15 s (the unload answers 409, the script says so and kills as before). The first start from it chose a slightly different split (CUDA0 layers 0-20 against 0-21). Upstream warns a profile learned from one kind of text can slow other kinds; this one learns from whatever Swift serves. To go back to the original-model profile, stop Strata, remove the `expert_profile_save` key from the config (otherwise the next save writes the file again), and delete the file.

### IQ3_XXS with `--adapt-async 1` and `STRATA_PF_FUSED=1` (measured 2026-11-02)

The two Swift switches together against the installed IQ3_XXS config (engine 0.1.55, both GPUs, 262k, images on, `--resident-experts`, conversation cache off). Same method as above: three rounds, arm order rotated, a restart before every run, median net t/s over 9 measured replies per cell.

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code 2k / 52k / 128k; essay 128k) | Free RAM while serving |
|---|---|---|---|---|
| Installed | 143 / 139 / 131 | 107 / 103 / 100 | 1,100 / 3,410 / 3,500; 2,070 | 24.0-24.7 GB |
| Both switches | 141 / 143 / 133 | 106 / 101 / 98 | 1,150 / 3,130 / 3,200; 1,910 | 25.8-26.1 GB |

- **Decode does not change** (every cell within 3%, inside the spread). `--adapt-async 1`'s 6-9% on Swift code does not show on IQ3_XXS.
- **Long prompts read 7-9% slower** with both, 2k prompts 4-5% faster. IQ3_XXS's RAM copy was already fully page-locked without `STRATA_PF_FUSED`, so it does not get the pinning gain Swift got; the fused layout only shrinks the copy (15.61 against 17.05 GiB, about 1.5 GB more free RAM). Why long reads get slower is not known.
- No errors, no LOW (626 MiB free on the desktop card with both), loads 86-126 s.

Not installed: `strata-iq3_xxs.json` is unchanged.

### UD-Q4_K_XL with `--adapt-async 1` and `STRATA_MMQ_KQ=1` (measured 2026-11-02)

`STRATA_PF_FUSED` does not cover this file's K-quant experts on CUDA (`F:\AI\strata\docs\QUANTS.md`), so the prompt lever tried instead was `STRATA_MMQ_KQ=1` (llama.cpp's MMQ kernels for the Q4_K / Q5_K experts of a prompt, instead of dequantizing to FP16; the start log says `K-quant prompt kernels from ...strata_kq.dll`). Engine 0.1.55, both GPUs, 262k, 36 GiB RAM budget, conversation cache off. Three arms, one variable each, three rounds with the order rotated and a restart before every run; median net t/s over 9 measured replies per cell:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code 2k / 52k / 128k; essay 128k) |
|---|---|---|---|
| Installed until 2026-11-02 | 59 / 62 / 59 | 60 / 60 / 59 | 215 / 973 / 1,058; 656 |
| `--adapt-async 1` (installed) | 75 / 77 / 73 | 74 / 73 / 70 | 214 / 954 / 1,037; 645 |
| `STRATA_MMQ_KQ=1` | 58 / 60 / 60 | 60 / 61 / 59 | 220 / 989 / 1,097; 696 |

- **`--adapt-async 1` decodes 20-27% faster at every depth**, on code and prose alike, three times its gain on Swift. Probably because this file has the most experts outside the GPU caches (71.7 GiB against ~29 GiB cached), so the adaptive tier swaps the most, and asynchronous swaps no longer hold up decode (not checked with `--stats`). Prompt reads are unchanged.
- **`STRATA_MMQ_KQ=1` reads prompts 2-7% faster** at the same decode speed, close to the spread, and it rounds differently from the FP16 path. Not installed.
- No errors, no LOW (904-923 MiB free on the desktop card), loads 66-71 s. **Free RAM while serving had a median of 1.0-1.5 GB** (minimum 0.7 GB, on the `--adapt-async` arm), with the memory saver off and 49.5 GB free before the first start.

**Prompt chunk size.** Every UD-Q4_K_XL start logs `WARNING: a prompt chunk of 8192 tokens lends 1269 cache slots to the prompt path, but only 0 of their experts fit in RAM: the others are read from the SSD on every chunk ... a smaller --prefill keeps them all in RAM`. Upstream's planner that picks a chunk from the host's memory runs on Linux only. A second bench, with `--adapt-async 1` in every arm, compared `--prefill auto` (8192 here) with 4096 and 2048: three rounds, one measured reply per cell, one cold prompt read per cell per round (t/s, round 1 / 2 / 3):

| Cold prompt read | Code 52k | Code 128k | Essay 52k | Essay 128k |
|---|---|---|---|---|
| `--prefill auto` (8192) | 956 / 972 / 973 | 1,044 / 1,057 / 1,054 | 268 / 267 / 268 | 651 / 656 / 655 |
| `--prefill 4096` | 638 / 637 / 638 | 638 / 635 / 639 | 266 / 271 / 267 | 479 / 478 / 478 |
| `--prefill 2048` (installed) | 1,074 / 1,216 / 1,208 | 1,107 / 1,210 / 1,204 | 725 / 203 / 206 | 547 / 841 / 835 |

- **2048 reads code 14-24% faster at depth** and prose at 128k 28% faster (rounds 2-3). Prose at 52k was 23% slower in 2 of 3 rounds; why is not known. 2k prompts are a single chunk and read the same (216-226 t/s) in every arm.
- **4096 is 35-40% slower than both**, so the chunk size is not "smaller is better"; the warning stays at every size (501 slots at 2048, 757 at 4096).
- Decode is the same in all three (70-79 t/s net). The essay at 52k reads far slower than at 128k in every arm, which suggests the bench's essay prompt at that depth is unusual, not the setting.

`strata-unsloth-ud-q4_k_xl.json` has `--adapt-async 1` and `--prefill 2048` since 2026-11-02 (it had `--prefill auto`); tool calls 3/3 with each.

### Swift 1.5 with `STRATA_EXCHANGE_ROTATE=1` (measured 2026-11-02)

An adaptive swap hands the buffer over instead of copying the dropped expert into the RAM copy (`F:\AI\strata\docs\EXCHANGE_ROTATION.md`; upstream 164 -> 188 tok/s on an RTX 5090, never measured on a layer split). Both arms were the installed Swift config with `expert_profile_save` removed and the learned profile loaded read-only, so the bench could not change it. Three rounds, order rotated, restart before every run, median net t/s over 9 replies:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code 2k / 52k / 128k) | Free RAM while serving |
|---|---|---|---|---|
| Installed | 131 / 130 / 130 | 93 / 90 / 89 | 845 / 1,388 / 1,789 | 20.1-20.3 GB |
| `STRATA_EXCHANGE_ROTATE=1` | 134 / 131 / 124 | 91 / 89 / 89 | 852 / 1,382 / 1,791 | 19.0-19.4 GB |

- **No gain:** every cell is within -5% to +3%, inside the spread. The start log confirms it ran (`exchange buffer rotation enabled: 192 buffers in 7 block sizes ... 1.51 GiB page-locked`), and it costs ~1 GB of free RAM. Not installed.
- The installed arm, now starting from the learned profile, matches the 2026-11-02 bench that started from the original-model profile (131 / 128 / 131 code, 90 / 90 / 88 prose); not a controlled comparison.
- No errors, no LOW (578 MiB free on the desktop card with rotation), loads 121-131 s.

### Engine 0.1.59 (Strata 0.2.13, measured 2026-11-13)

`UPDATE.bat` took the code from v0.2.11-4 to v0.2.13.1-160 but left the engine at 0.1.57, which setup had installed on 2026-11-05 when it set up UD-IQ3_XXS. Since 0.2.10 setup fetches an engine only when the installed one is older than its `MIN_ENGINE` (still 0.1.46), so 0.1.59 was installed by hand from the signed feed (the command is in [AGENTS.md](./AGENTS.md#strata-state-and-updating-it)). 0.1.57 is in `F:\AI\strata\engine\.previous`. The update reset UD-Q4_K_XL's `--prefill 2048` to `auto`; it was put back. Every other config and `run-*.bat` came through byte-identical.

Swift 1.5 IQ3_S, one `bench-depth.ps1` run on each engine (5 measured replies per cell), same night, a restart before each. One run per arm and no interleaving, so these are estimates:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k | Cold prompt read, t/s (code 2k / 52k / 128k) |
|---|---|---|---|
| Engine 0.1.57 | 143 / 133 / 130 | 93 / 93 / 90 | 625 / 1,247 / 1,586 |
| Engine 0.1.59 | 132 / 133 / 129 | 91 / 94 / 91 | 638 / 1,254 / 1,582 |

The 2k code gap (143 against 132, 8%) is the only difference beyond 3%, and the three later 0.1.59 runs below (133-138, under other conditions: Firefox open, the learned profile changing) do not repeat it. Treat the engines as equal until an interleaved, 3-run comparison says otherwise.

**Swift's RAM copy no longer pins.** On 0.1.57 and 0.1.59 its start log says `page-locking refused (out of memory)` for the 23.41 GiB copy, locked with `VirtualLock` instead. On 0.1.55 with `STRATA_PF_FUSED=1` the 23.15 GiB copy pinned (2026-11-02). The start logs also show less available RAM at that point: 14.4 GiB against 21.2 GiB on the last pinned start, with 13-16 GB free while serving against 20-24 GB on 2026-11-02. Which of the two (engine or what else held RAM that night) refused the pin is not known. Prompt reads match the unpinned 2026-11-02 numbers (660 / 1,280 / 1,640), not the pinned ones (780 / 1,390 / 1,800).

### Engine 0.1.69 (Strata 0.2.22, measured 2026-11-25)

`F:\AI\strata` is a plain clone of `Niko1221/Strata` (no fork, no local commits); `UPDATE.bat` took it from v0.2.21 to v0.2.22. Every `strata-*.json` and `run-*.bat` came through byte-identical (copies in `F:\AI\strata-backup-pre-0.2.22`). The Qwen engine went 0.1.66 -> 0.1.69 by the `engine_from_feed` snippet in [AGENTS.md](./AGENTS.md#strata-state-and-updating-it) (0.1.66 is in `terminal\engine\.previous`), and the Inkling engine 0.1.67 -> 0.1.69 by `shape_engine.ensure("inkling2", ...)`; both test-started cleanly. What the 0.2.22 release notes change for this PC: Inkling gets the model card's temperature 1.0 when a request names none (configs here already set it), Claude Code's default 31,999-token thinking budget is held to 8,192 at "high", `/v1/responses` sends a keep-alive during long tool calls, the app's server answers only its own page (Pi, Hermes and opencode use `/v1` and are unaffected), and a 2-card layer split has `STRATA_SPLIT_LEND_RESERVE=0` as an opt-in (below). The Inkling two-card garbage-answer fix (#7093) is for RAM-held experts on a card that cannot compute them; this PC's split holds none.

**The start is LOW on the desktop card.** Swift on 0.1.69 with the installed `--vram-reserve-later-mib 1310` printed `CUDA1: 0 MiB of VRAM free with everything loaded - LOW` (0.1.66 printed 1,361 MiB) and a new line: the split planned to keep 1,406 MiB free there, `1406 MiB went to something the plan did not count`. The log's suggestions (2078, then 2505) were applied in two restarts; at **2505** the start prints 738 MiB free and no LOW line. Each step of the flag moved the free figure by less than the step (+768 MiB of reserve gave +341 MiB free), so the unplanned allocation is about 1.8 GiB on the desktop card with this engine; it was not traced to a cause. The desktop card's expert cache is 6,864 slots at 2505 against 7,469 at 1310 (8% fewer).

Swift 1.5 IQ3_S, `bench-depth.ps1 -Runs 3` (3 measured replies per cell), one run each, a fresh start, nothing else on the GPUs (the first run, 16:21, shared the PC with a 24 GB download and is not used). Tool calls 3/3, no errors. The RAM copy pinned (22.09 GiB in 11 s). Net tok/s:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k |
|---|---|---|
| Engine 0.1.57, 2026-11-13 | 143 / 133 / 130 | 93 / 93 / 90 |
| Engine 0.1.59, 2026-11-13 | 132 / 133 / 129 | 91 / 94 / 91 |
| Engine 0.1.69, reserve 2505, 2026-11-25 | 126 / 117 / 110 | 94 / 92 / 90 |

Essay decode is unchanged. **Code decode is 12-15% lower at 52k and 128k** than on 0.1.57 and 0.1.59 (117 and 110 against 133 and 129; 5% at 2k, 126 against 132-143). Three runs, one per engine, different days and a different reserve, so this is an estimate and does not separate the engine from the reserve: the 605 experts the larger reserve took off the desktop card are a likely part of it. Prompt reads were not measured. Untried: `STRATA_SPLIT_LEND_RESERVE=0` in the config's `env` (upstream: decode +5.5% to +9% on a 2-card split, a cold 18K-token prompt 4.6-17% slower) and lowering `--vram-reserve-later-mib` again once the desktop card has less on it. Inkling SQ-20 on 0.1.69 (config unchanged, two-GPU split at 368,640): started, tool calls 3/3, 2k code 55.9 tok/s and essay 55.6 (58 on 0.1.67, one sample).

Logs: `logs\bench-depth-20261125-1630.txt` (Swift), `logs\bench-depth-20261125-1658.txt` (Inkling), `logs\tool-calls-20261125-*.json`.

### Engine 0.1.73 (measured 2026-12-05)

The clone stayed on v0.2.27. The Qwen engine went 0.1.70 -> 0.1.73 by the `engine_from_feed` snippet (0.1.70 in `terminal\engine\.previous`), the Inkling engine 0.1.71 -> 0.1.73 by `shape_engine.ensure("inkling2", <feed>)`, both test-started by the installer; configs and `run-*.bat` copied to `F:\AI\strata-backup-pre-0.1.73` first and not touched. The feed also offers Control 0.1.74.4, the desktop app's component, which the terminal launch does not use (no `control` folder under `%LOCALAPPDATA%\Strata\components`); not installed. The Qwen4 engine (`q4_lite` 0.1.74) is still the newest.

**Swift on 0.1.73.** No LOW line (1,506 and 3,164 MiB free with everything loaded), RAM copy page-locked (23.09 GiB in 11 s), tool calls 3/3. `bench-depth.ps1 -Runs 3`, one run, CPU idle, net tok/s at 2k / 52k / 128k: code 121 / 119 / 118 and essay 93 / 94 / 86, against 120 / 119 / 108 and 87 / 89 / 76 on 0.1.70 (one run each, so an estimate: level at 2k, faster at 128k). Log: `logs\bench-depth-20261205-0147.txt`. **Inkling SQ-20 (split) on 0.1.73:** starts, tool calls 3/3; not benched.

### Engine 0.1.70 (Strata 0.2.23, measured 2026-12-01)

`UPDATE.bat` took the clone from v0.2.22 to v0.2.23 (`8db8753d5`); every `strata-*.json` and `run-*.bat` came through byte-identical (copies and checksums in `F:\AI\strata-backup-pre-0.2.23`). It also downloaded the DFlash 2 drafter (`dflash2.safetensors`, 552 MB) for the Inkling SQ-20 install. The Qwen engine went 0.1.69 -> 0.1.70 by the `engine_from_feed` snippet (0.1.69 in `terminal\engine\.previous`), the Inkling engine 0.1.69 -> 0.1.71 by `shape_engine.ensure("inkling2", ...)`, which test-started it. What the release notes change for this PC:

- **Qwen engine 0.1.70** is mainly a rebuild for a Windows crash at start with GGUF models (#7131, #7155, #7206), which this PC never hit. Also on by default: 4-row CPU expert kernels when two or more tokens share an expert (`STRATA_DOT_X4=0` restores 0.2.22). Opt-in: `--turbo` / `--turbo-max`, which skip the weakest expert picks in late layers (lossy: tool calls 22/26 against 23/26 on an RTX 4090).
- **Inkling engine 0.1.71:** many-user throughput, IQ3_S prompt reads about 2x, and DFlash 2 replacing DSpark as the default drafter. Measured below.
- **New SQ-20 "v2" file** (`Inkling-2-Mini-SQv2-20.strata`, 19.37 GB, with `Inkling-2-Mini-Vision-v2.strata`): the same lossless weights in a re-laid file whose sections are 16 KiB-aligned (header table at `0x20` with a `tile_layout_id`; `tools\squant\strata_format.py`). Upstream offers only this file from 0.2.23 on and keeps the old one running. Installed 2026-12-01 (SHA-256 of both matched the pin in `strata_control\inkling_family.py`); both Inkling configs point at it, the old files stay beside it.

**Swift on 0.1.70.** No LOW line (1,504 and 1,956 MiB free with everything loaded on the two cards, reserve 3092), RAM copy page-locked (23.08 GiB in 12 s), tool calls 3/3. `bench-depth.ps1 -Runs 3`, one run, CPU idle, net tok/s: code 120 / 119 / 108 and essay 87 / 89 / 76 at 2k / 52k / 128k, against 126 / 117 / 110 and 94 / 92 / 90 on 0.1.69 (one run each, so an estimate: code level, essay lower at 128k). **A run the same afternoon while another session ran a pytest suite (CPU at ~40%) gave 94 / 77 / 84 on code**: Swift's CPU workers make it sensitive to other CPU load, so check the CPU before trusting a Swift number. Logs: `logs\bench-depth-20261201-1528.txt` (quiet), `-1417.txt` (loaded).

**Inkling SQ-20 on 0.1.71: drafters and the v2 file.** `bench-depth.ps1 -Depth 2000,51000 -Runs 3` (the 51k cell came out at 49,981 tokens), thinking off, temperature 1.0, one run per arm unless noted, net tok/s:

| Config, file, drafter | Code 2k / 50k | Essay 2k / 50k | KV tokens in VRAM (rest in host RAM) |
|---|---|---|---|
| GPU 1 alone, v1, DFlash 2 (the new default) | 73.5 / **14.7** | 68.4 / **14.9** | 41,728 |
| GPU 1 alone, v1, no drafter | 71.8 / 59.9 | 71.8 / 60.0 | 51,200 |
| GPU 1 alone, v1, DSpark (`STRATA_INK_DRAFTER=dspark`) | 84.3 / 58.9 | 66.2 / 52.8 | 56,064 |
| GPU 1 alone, **v2, DSpark** (installed) | **93.3 / 60.6** | 65.7 / 51.3 | 55,552 |
| GPU 1 alone, v1, DSpark, engine 0.1.69 (2026-11-26) | 85.0 / 59.6 | 66.5 / 53.5 | 56,320 |
| Split, v1, two rounds | 52.4, 48.5 / 47.0 | 52.2, 53.9 / 46.9 | all 368,640 |
| Split, **v2**, two rounds (installed) | 50.6, 54.6 / 45.5, 46.1 | 50.9, 54.8 / 32.4, 46.9 | all 368,640 |

- **No drafter runs on the two-GPU split.** The split's engine path loads none: no `[InkDFlash2]` line, `draft_n` 0, also with `STRATA_INK_DFLASH2_FORCE=1` (tried, not kept), although 12.8 GiB of VRAM is free. The release note's rule (no drafter when part of the model sits in RAM) is not the reason here; the split simply has no drafting.
- **DFlash 2 loses on this PC.** On GPU 1 alone it takes 432 MiB, which shrinks the VRAM part of the context from ~56k to 41,728 tokens, so a 50k prompt already reads its cache over PCIe: 14.7 tok/s. At 2k it is about level with no drafter (+2% code, -5% essay) and 13% behind DSpark on code. 0.2.23 maps the old `"drafting": "dspark"` to DFlash 2, so the GPU 1 config now sets `"env": {"STRATA_INK_DRAFTER": "dspark"}`, which selects DSpark (its weights are inside both the v1 and v2 files).
- **DSpark helps only code at 2k** (+17% over no drafter); on the essay and at 50k no drafter is level or faster, as its acceptance is 0.21-0.24 on prose.
- **v2 against v1:** the split is the same within its spread (the 32.4 essay cell is one run, not repeated in the second round). On GPU 1 v2 read 93.3 on code at 2k against 84-85 for v1 in three sessions (one run, acceptance 0.45 against 0.40, so likely sampling luck); 50k equal. Tool calls 3/3 on both configs with v2.
- Other sessions' CPU jobs ran during the first split and GPU 1 runs; Inkling holds every expert on the GPU, so it is less sensitive than Swift. Logs: `logs\bench-depth-20261201-14{29,32,35,46,52,57}.txt`, `-1504.txt`, `-1512.txt`, `-1520.txt`.

### Strata 0.2.46 code (2026-12-29)

Code v0.2.44 -> v0.2.46 (`UPDATE.bat`; configs and `run-*.bat` byte-identical). The engines stay on 0.1.94 until a
GPU-free window: the feed offers 0.1.97 for Windows CUDA, and nothing on the new code has been load-tested yet.

### Strata 0.2.44, engine 0.1.94 (measured 2026-12-29)

Code v0.2.31 -> v0.2.44, main engine 0.1.73 -> 0.1.94 (`engine_from_feed`), Qwen4 engine 0.1.79 -> 0.1.94
(`shape_engine.ensure`; the Qwen4 configs' `vision.exe` moved with it). The `strata-*.json` configs stayed
byte-identical through the update. Net tok/s from `bench-depth.ps1 -Runs 3 -Warm 1 -Temperature 0`, one run per arm,
2k / 52k / 128k, both GPUs undervolted.

| | Old engine, code | 0.1.94, code | Old engine, essay | 0.1.94, essay |
|---|---|---|---|---|
| `qwen4-35b-a3b-custom-ud-q8-k-xl` | 243 / 226 / 204 | 255 / 261 / 225 | 159 / 156 / 139 | 165 / 162 / 150 |
| `swift-iq3_s` | 135 / 125 / 128 | 147 / 139 / 136 | 104 / 100 / 97 | 104 / 99 / 96 |

**Swift reads prompts 6-19% slower on 0.1.94** (924-1619 tok/s at code depths across two runs, against 1144-1749),
and its start log now says `page-locking refused (out of memory)`; the RAM copy is locked with `VirtualLock` instead.
Not reported upstream.

### Swift 1.5 IQ3_S against Unsloth 3.1 UD-IQ3_XXS (measured 2026-11-13)

Swift 1.5 GSQ-RCO IQ3_S (84 GB, the default) against Unsloth's Dynamic 3.1 UD-IQ3_XXS (83.6 GB, installed 2026-11-05, first started for this test, deleted 2026-11-16), the same size. Engine 0.1.59, both GPUs, 262k context, images on, `--resident-experts`, conversation cache off, memory saver off, Firefox open (see the LOW bullet below). Three rounds, the arm order swapped each round, a Strata restart before every arm, then a short warm-up reply and 30 s of settle. Each arm per round ran `test-tool-calls.ps1` (3 runs), `bench-depth.ps1` and `bench-thinking.ps1 -Arms off -Effort xhigh` (20 HumanEval and 30 MATH tasks, 32,768-token cap).

| | Solved, math / code | Wall s per task, median | Wall s per 50-task round, median (range) | Thinking tokens, median | Net t/s, code 2k / 52k / 128k | Net t/s, essay 2k / 52k / 128k | Cold prompt read, t/s (code 2k / 52k / 128k) | Load | Free RAM while serving | Tool calls |
|---|---|---|---|---|---|---|---|---|---|---|
| Swift 1.5 IQ3_S | 90/90, 60/60 | 6.5 | 948 (815-1,062) | 347 | 137 / 135 / 130 | 92 / 95 / 89 | 666 / 1,259 / 1,584 | 115-132 s | 13.2-13.8 GB | 9/9 |
| Unsloth 3.1 UD-IQ3_XXS | 90/90, 58/60 | 6.8 | 1,547 (1,524-1,569) | 444 | 145 / 138 / 132 | 107 / 101 / 96 | 627 / 2,148 / 2,267 | 125-136 s | 7.9-8.9 GB | 8/9 |

- **Swift finishes the 50 tasks 1.6x sooner** (948 s against 1,547 s per round) and solved every task in every round. On the 148 task-rounds both arms solved, UD-IQ3_XXS thought a median 1.39x as many tokens per task and took a median 1.15x as long (+0.8 s); Swift was faster on 100 of the 148, and their summed time was 2,653 s against 4,181 s. The totals gap is wider than the median gap because UD-IQ3_XXS thinks much longer on the hard tasks.
- **UD-IQ3_XXS hits the thinking limit more often.** With a 32,768-token cap Strata closes the thinking at 24,576 tokens so the answer has room (`thinking limited to 24576 of max_tokens 32768` in the server log). UD-IQ3_XXS reached that limit 5 times in 150 tasks (HumanEval/32 in all three rounds, HumanEval/47 once, one math task); Swift reached it once (HumanEval/32). Both UD-IQ3_XXS code failures, HumanEval/32 and /47 in round 1, came after the limit.
- **UD-IQ3_XXS is faster per token**: 1-6% on code, 6-16% on prose, and it reads long prompts 70% faster (2,148 against 1,259 t/s at 52k; a 128k prompt in ~57 s against ~81 s). Neither arm's RAM copy pinned (`page-locking refused`, 24.63 GiB for UD-IQ3_XXS). Its config sets `STRATA_HC_Q8=1`, which 0.2.13 made the engine's default for Unsloth UD files on CUDA.
- **UD-IQ3_XXS leaves ~5 GB less RAM free** (7.9-8.9 GB against 13.2-13.8 GB). Its load is about the same.
- Tool calls: one UD-IQ3_XXS run failed the second turn (the answer lacked the tool result's value), as did one of 3 at its first start (10/12 in all); Swift passed 9/9.
- The thinking per task varies more than the speed between rounds: Swift's round totals span 815-1,062 s, mostly from HumanEval/32 (167, 32 and 252 s).
- Swift's GPU caches start from its own learned expert profile, which kept learning between rounds; UD-IQ3_XXS's start from `expert-profile.bin`, built on the original model.
- **Rounds 2 and 3 started with LOW VRAM on the desktop card**: Swift 314 MiB both times (the learned profile moved its split from layers 0-19 / 20-47 to 0-18 / 19-47, one more layer on the desktop card; the log asked for `--vram-reserve-later-mib 1764`), UD-IQ3_XXS 446 and then 183 MiB with the split unchanged (it asked for 1632, then 1895). The first UD-IQ3_XXS start had opened Firefox on the desktop card (its `run-*.bat`, see below) and Firefox stayed open through all three rounds, which probably explains UD-IQ3_XXS's free VRAM falling round by round (723, 690, 577, 446, 183 MiB). No round got slower: per-round code t/s at 2k were 133 / 137 / 138 for Swift and 145 / 147 / 144 for UD-IQ3_XXS. No request failed.
- UD-IQ3_XXS's `run-*.bat`, written by setup on 2026-11-05, started the server on port 8080 (signal-cli's) with `--open`, unlike the other sizes. Its first start answered on 8080 and opened a browser; the script now passes `--port 8411` without `--open`, as the others do.
- No request errors. UD-IQ3_XXS's shard 4 has the same size as IQ3_XXS's shard 2 but a different SHA-256, so the two cannot share a hardlink.
- Logs: `logs\compare-20261113.console.txt`, `logs\compare-20261113.aggregate.txt`, `logs\bench-thinking-cmp-*`, `logs\bench-depth-cmp-*`, `logs\tool-calls-cmp-*`.

**Sampling.** Every config sets `"sampling": {"temperature": 1.0, "top_p": 0.95, "top_k": 20, "min_p": 0.0}`, the values the router's Qwen3.8 presets use. Without that block Strata decodes greedy (temperature 0) when a client sends no temperature, and greedy decoding is reported to loop on tool calls. A client that sends its own values, such as Pi, still wins. `F:\AI\strata\UPDATE.bat` updates the code; since 0.2.10 a newer engine needs the extra step in [AGENTS.md](./AGENTS.md#strata-state-and-updating-it).

### Memory saver

With `--resident-experts` (2026-11-01) Swift and IQ3_XXS leave 21-28 GB of RAM free with the usual apps closed by hand, so the memory saver matters mostly for UD-Q4_K_XL (~4 GB free that way, ~3 GB with SonarLint running). With those apps open, expect less on every size. Before that, Strata left 2.5-4.1 GB free on IQ3_XXS even with the saver on (median, 2026-10-19, engine 0.1.45), so other apps' memory decided whether Windows started paging. **Memory saver** in the tray measures what is running and shows a checklist with each app's private memory and what you lose while it is closed. Tick what to close; the ticks are saved in `memory-saver.choices.json` (not tracked) and preselected next time. Click the menu item again to reopen exactly what it closed. While it is on, **Memory saver: close apps again...** opens the same checklist, showing what runs now, so you can close apps you reopened in the meantime and change the ticks; the next reopen still starts each app once. A restart turns the saver off: Windows' startup has launched those apps again, so the tray shows it off and nothing is reopened twice.

| Group | Rows | How it closes and reopens |
|---|---|---|
| Tested apps | WSL, Docker Desktop, Discord, OneDrive | WSL: `wsl --shutdown`, stopping Docker Desktop first if it runs and restarting it, with its running containers, on reopen. Docker: `docker desktop stop` / `start`, then restarts the containers that were running (`boxel-sonarqube` has no restart policy). Discord and OneDrive restart minimized. |
| Other apps | Anything in your session above 100 MB that is safe to close, such as Firefox or PowerToys, one row per install folder | Asked to close, then ended like Task Manager's End task after 10 s; its Windows programs are reopened with the command line they were started with. A command-line program is closed only when one of the app's Windows programs started it or it started one, and is never opened on its own: until 2026-12-16 Git's folder counted as an app, so turning the saver on ended the `tail` and `grep` of running agent sessions and turning it off opened each again in a terminal window. Shells, interpreters, VS Code, Claude, this repo's servers, drivers' helpers, security software and Store apps are never offered. |
| VS Code extensions, services | Extensions' language servers above 100 MB; third-party services above 20 MB | Information only. Free an extension in VS Code; a window opened before you disabled it keeps it until **Developer: Reload Window**. Stopping a service needs admin. |

Measured 2026-10-10: WSL with Docker and SonarQube running freed 6.0 GB (27.4 → 33.4 GB free); Discord, OneDrive and Docker Desktop (VM included) freed 3.3 GB. NVIDIA App and NVIDIA Overlay are not offered: NVIDIA's services restart them within a minute. Turn the overlay off in NVIDIA App's settings instead.

From PowerShell: `.\memory-saver.ps1 -Mode Status` lists the candidates with the saved ticks, `-Mode On` closes the ticked apps (run again while on, it closes the ones reopened since), `-Mode Reapply` does only the second part and refuses when the saver is off, `-Mode Off` reopens them, and `-Mode List` prints the candidates as JSON.

## Qwen4-35B-A3B on Strata (measured 2026-12-04 and 2026-12-05)

[Qwen4-35B-A3B](https://huggingface.co/Qwen/Qwen4-35B-A3B) (released 2026-12-03, 3B active, native 1M context, images) replaced Qwen3.6-35B-A3B. It runs on Strata (code v0.2.31 since 2026-12-14, v0.2.28+ from 2026-12-07) with its own engine, `strata-q4-lite` (0.1.79 since 2026-12-14, 0.1.77 from 2026-12-11, 0.1.76 from 2026-12-07, before that 0.1.74), drafting with DFlash2 since 2026-12-14 ([below](#dflash2-drafting-and-engine-0179-measured-2026-12-14)), installed as a component in `%LOCALAPPDATA%\Strata\components\shapes\q4_lite\`. Two solo builds of Qwen's own weights, both started from the tray's Strata menu or `start-strata.ps1 -Model <size>` (a third size serves [three conversations at once](#qwen4-with-three-slots-measured-2026-12-10), a fourth runs [the Swift fine-tune](#swift-qwen4-q8_k_xl-measured-2026-12-11), and a fifth [an abliterated
backup](#abliterated-qwen4-q8_k_xl-measured-2026-12-13)):

| Size (`-Model`) | Weights | GPUs | Context | Code tok/s at 2k / 52k / 128k | Essay tok/s | Screenshot (24 codes) |
|---|---|---|---|---|---|---|
| `qwen4-35b-a3b-custom-ud-q8-k-xl` | UD-Q8_K_XL, near full precision | both | 1M | 179 / 168 / 154 | 148 / 136 / 128 | 22-23 |
| `qwen4-35b-a3b-ud-q4_k_xl` | UD-Q4_K_XL | GPU 1 only (runs with GPU 0 reserved) | 1M | 192 / 176 / 166 | 159 / 147 / 139 | 22-23 |

Net tok/s from `bench-depth.ps1`, medians of 5, thinking off (`logs\bench-depth-20261204-1814.txt`, `logs\bench-depth-20261205-0121.txt`); both GPUs undervolted as usual. These are engine 0.1.74 with the first drafter; for what is installed now (DFlash2 on engine 0.1.79, code 22-28% faster than this table, prose 2-9%) see [§ DFlash2 drafting and engine 0.1.79](#dflash2-drafting-and-engine-0179-measured-2026-12-14). The single-card build is faster because Q4 weights are smaller; it is not the more accurate one. **Both answer as `qwen4-35b-a3b-ud-q4_k_xl`**, because Strata 0.2.27 turns pictures and the draft layer off for a Qwen4 model id it does not know; client display names say which weights run.

- **Long context.** A code hidden in the prompt was found at 377,083, 798,299 and 1,031,496 tokens on the two-GPU build (96, 261 and 388 s; peak 23,742 / 21,010 MiB) and at 798,299 tokens on the single card (499 s; `logs\qwen4-needle-20261204.txt`, `logs\single_card_checks-20261205.txt`). Strata's start warning that 1M is past the trained context of 262,144 is wrong for this model: the GGUF says 1,048,576.
- **Memory.** Two GPUs: 2,568 / 1,400 MiB of VRAM free with everything loaded on 0.1.74 (1,472 / 1,922 MiB on 0.1.76, 2026-12-07), all 10,240 experts in VRAM, ~18 GB of RAM free. Single card: 590 MiB free on GPU 1, 8,296 of 10,240 experts on the card and 6.27 GiB in page-locked RAM, ~17.5 GB of RAM free.
- **Tool calls** 3/3 on both.
- **Pictures.** At setup's default picture limit (`vision.max_tokens` 300, a 640x480 image) it read 0-1 of 24 codes in a 1920x1080 screenshot with 15 px text and made up the rest; at 1024 it read 22, at 2048 22-23. Both configs use 2048. The two-GPU build runs the picture reader on the GPU (`"gpu": true` in its `vision` section: first picture 4.6 s instead of 41 s, ~1.1 GB of VRAM); the single card has no room for it and reads on the CPU (38 s for the first picture). Test: `logs\screenshot_test.py`.
- **Handover.** `stop-strata.ps1` stops the new engine, and with Qwen4 loaded a router load made the tray unload Strata within ~12 s (2026-12-05, tray rebuilt with the two-size changes).
- **Setup by hand.** Setup wrote one-GPU configs; the two-GPU one got `gpu` [0, 1], `layer_split` auto, `sampling`, `before_load`, `idle_unload_s`, `reasoning_effort`, and `--vram-reserve-mib 1344`, `--vram-reserve-later-mib 1728`, `--conversation-cache-mib 0`, `--resident-experts` in `args`.

### DFlash2 drafting and engine 0.1.79 (measured 2026-12-14)

Strata 0.2.29 added DFlash2 as an opt-in drafter for Qwen4 (RadixArk's
[Qwen4-35B-A3B-Dflash2](https://huggingface.co/RadixArk/Qwen4-35B-A3B-Dflash2), Apache-2.0), with MTP left as the
default. On 2026-12-14 the clone went from `v0.2.28-350` to v0.2.31 (`53f58154d`; `UPDATE.bat` left every
`strata-*.json` and `run-*.bat` byte-identical, copies in `F:\AI\strata-backup-pre-0.2.31`), and the Qwen4 engine went
from 0.1.77 to 0.1.79 through `shape_engine.ensure("q4_lite", <feed>)`, which test-started it. The Qwen engine stays at
0.1.73, still the newest. **All six Qwen4 configs now set `"drafting": "dflash2"`.** The drafter was fetched once with
`strata.py drafting fetch --config strata-qwen4-35b-a3b-custom-swift-q8-k-xl.json`: 0.79 GB downloaded and packed to
`F:\AI\Strata-data\dflash2\qwen4-35b-a3b-dflash2.q4_0-selq4.pack` (0.22 GB), which every Qwen4 config uses. Without
that pack a start falls back to MTP and the log says `Drafting: MTP (the DFlash2 drafter isn't downloaded yet)`. To go
back to MTP, set `"drafting": "off"` again (with `"off"`, the configs' own `--spec 2` and the `mtp-rt` folder give MTP).

What the new versions change for these configs:

- **DFlash2 (the gain, below).** In the start log, `DFlash2 drafter on ... no MTP layer is loaded`. It takes 449 MiB of
  VRAM against MTP's 927 MiB.
- Engine 0.1.79: according to the release notes, new options are off by default and speed is within about 1% of
  0.1.77. A picture sent while the three-slot sizes are busy now waits for a slot instead of failing with HTTP 400.
- Code: Qwen4 on `strata-q4-lite` now lists image input in `/v1/models`, a setup re-run keeps a GGUF build's picture
  budget and GPU picture reader, and a custom Qwen4 GGUF keeps its MTP layer. The new main-engine route for v3
  `.strata` tiers does not touch these configs: a saved config keeps the route its setup chose. The rest (ModelScope
  downloads, app fixes, new community builds) does not apply here.

`bench-depth.ps1 -Depth 2000,52000 -Runs 3`, thinking off, net tok/s, both GPUs undervolted as usual, memory saver
off. Arms were interleaved, three rounds each, with a restart before each round. The table gives the median of the
round medians:

| Size | Drafter | Code 2k / 52k | Essay 2k / 52k | Acceptance code / essay |
|---|---|---|---|---|
| `qwen4-35b-a3b-custom-swift-q8-k-xl` (both GPUs) | MTP | 178.5 / 174.9 | 147.1 / 133.5 | 0.75-0.80 / 0.51-0.55 |
| | **DFlash2** | **222.9 / 214.1** (+25% / +22%) | 148.5 / 144.6 (+1% / +8%) | 0.66-0.72 / 0.46-0.49 |
| `qwen4-35b-a3b-ud-q4_k_xl` (GPU 1 alone) | MTP | 206.3 / 187.7 | 164.7 / 150.6 | 0.75-0.80 / 0.51-0.56 |
| | **DFlash2** | **235.4 / 226.0** (+14% / +20%) | 162.8 / 156.1 (-1% / +4%) | 0.62-0.70 / 0.47-0.50 |

- **Code is 14-25% faster and prose is level or a little faster.** DFlash2 drafts more tokens per step at a lower
  acceptance rate, so more tokens land. A 52k code round on the two-GPU build fell to 192.1 (the other two were 214.1
  and 225.5), and the same cell on the single card ranged from 202.7 to 231.7. Logs: Swift `logs\bench-depth-20261214-{1235,1242,1249}.txt`
  (DFlash2) and `-{1222,1238,1246}.txt` (MTP), single card `-{1257,1304,1311}.txt` and `-{1253,1300,1307}.txt`.
- **Three slots** (`qwen4-35b-a3b-q8-par3`, `bench-concurrent.py --streams 1,2,3`, two rounds per arm, restarts
  interleaved, `logs\bench-concurrent-df2-qwen4-35b-a3b-q8-par3.jsonl`): MTP gave 167-184 tok/s for one
  stream, 159-160 total for two and 180-188 total for three (59-62 each). DFlash2 gave 207-213, 185-196 and 214-226
  total (65-70 each), with one drafter per request. The MTP arm ran without `STRATA_BATCH_MTP`: neither par3 config
  carries it (nor did they before 0.2.31). With it, [§ Qwen4 with three slots](#qwen4-with-three-slots-measured-2026-12-10)
  measured 188 for one stream and 213 total for three on engine 0.1.76, so against batched MTP DFlash2 gains on one
  stream and is level to 6% ahead at three. Going back to MTP on a par3 size wants `"env": {"STRATA_BATCH_MTP": "1"}`
  as well. `qwen4-35b-a3b-swift-q8-par3` was set the same way and measured on 2026-12-17
  ([below](#qwen4-with-three-slots-measured-2026-12-10)).
- **The other two-GPU sizes** have the same layout and engine path as Swift. One DFlash2 round on
  `custom-ud-q8-k-xl` gave code 226.2 / 205.2 and essay 157.6 / 148.1 (`-1352.txt`; Unsloth's Q8 was level with Swift
  on MTP, [below](#swift-qwen4-q8_k_xl-measured-2026-12-11)), tool calls 3/3. `custom-abliterated-q8-k-xl` was switched
  without a bench.
- **Checks on DFlash2:** no VRAM LOW line (two GPUs 1,456 / 1,605 MiB free with everything loaded; single card
  1,454 MiB, up from 1,360 with MTP). Tool calls 3/3 on Swift, Unsloth Q8 and par3. The screenshot test read 23/24 codes on Swift
  (3.9 s first, 1.2 s after) and on par3 (3.4 s). A long-context needle was not run with DFlash2: the target model
  checks every drafted token, so a drafter changes speed, not the answer.
- **Engine 0.1.77 against 0.1.79 on MTP** was not A/B'd. A single warm round on 0.1.77 just before the update
  (`-1217.txt`) gave code 192.8 / 170.0 and essay 145.0 / 136.2, inside the spread of the 0.1.79 MTP rounds above
  except for 2k code.

### The 2026-12-07 drafter and engine 0.1.76 (measured 2026-12-07)

Qwen replaced the MTP (draft layer) weights in [Qwen/Qwen4-35B-A3B](https://huggingface.co/Qwen/Qwen4-35B-A3B/commit/e45bb9529f2e6c3f4c2c91984926a3e1619f296d) on 2026-12-07 ("Update MTP weights (1207)", revision `e45bb95`). Strata's setup builds the draft runtime (`mtp-rt` beside each build's weights) from the revision it pins, still the older `849378c` on Strata main of 2026-12-07, so the new one was built by hand with Strata's own chain and copied into both folders (`qwen4-35b-a3b\mtp-rt`, `qwen4-ud-q8_k_xl\mtp-rt`; the two were byte-identical before and are again):

```powershell
cd F:\AI\strata\terminal
$w = 'F:\AI\Strata-data\models\_mtp-build'
.\.venv\Scripts\python.exe tools\mtp_fetch.py fetch --out "$w\mtp-bf16" --repo https://huggingface.co/Qwen/Qwen4-35B-A3B/resolve/e45bb9529f2e6c3f4c2c91984926a3e1619f296d/
.\.venv\Scripts\python.exe tools\mtp_pack.py --src "$w\mtp-bf16" --experts q8_0 --out "$w\mtp-bf16\mtp-q8_0.gguf"
.\.venv\Scripts\python.exe tools\mtp_rt.py --gguf "$w\mtp-bf16\mtp-q8_0.gguf" --out "$w\mtp-rt"
```

The fetch reads 1.72 GB of BF16 tensors by range requests. With `--repo` they are not checked against a known SHA-256 the way setup's pinned revision is; `mtp_fetch.py verify` with the same `--repo` passed against the fetch's own manifest. Setup reuses an `mtp-rt` that exists, so `setup.py --update` keeps it. Since Strata 0.2.29 setup pins this new revision itself (`HF_REVISION` in `terminal\strata_control\qwen4_family.py` is `e45bb95` on v0.2.31), so a reinstall no longer brings back the old drafter.

Net tok/s from `bench-depth.ps1 -Depth 2000,52000`, thinking off, both GPUs undervolted as usual. Drafter A/B on the two-GPU build, engine 0.1.74, three interleaved rounds per arm, each a median of 5, medians shown (`logs\bench-depth-20261207-1528.txt` to `-1549.txt`):

| Drafter | Code 2k / 52k | Essay 2k / 52k | Acceptance code / essay |
|---|---|---|---|
| old (`849378c`) | 180.5 / 164.4 | 147.5 / 137.0 | 0.81 / 0.67 |
| new (`e45bb95`) | 187.9 / 178.8 (+4% / +9%) | 149.5 / 136.1 (+1% / -1%) | 0.79 / 0.54 |

**Code is 4-9% faster, prose unchanged.** The new drafter proposes more tokens per step (about 590 drafted for an 800-token reply against 545), so its acceptance ratio falls while more tokens land. `--spec 4` instead of setup's 3 (`qwen4_mtp_spec`, one round) gave code 196.2 / 179.0 but prose 143.6 / 130.1, so the configs stay at 3.

Engine 0.1.76 with the new drafter, one round each: two GPUs code 182.7 / 176.4, essay 146.5 / 139.8 (within the rounds above); single card code 200.0 / 185.5, essay 159.8 / 149.4 against 192.4 / 175.8 and 158.6 / 147.1 on 2026-12-05 (0.1.74, old drafter). Both: no VRAM LOW in the start log (two GPUs 1,472 / 1,922 MiB free, single card 590 MiB on GPU 1), tool calls 3/3, screenshot 23/24 codes (two GPUs 4.1 s, single card 39 s).

### Unsloth Dynamic 3.5 files (measured 2026-12-29)

Unsloth replaced the Q4_K_XL and Q8_K_XL shard 1 files under the same names on 2026-12-28 (Q6_K_XL was not
re-uploaded). Shard 2 is unchanged.

- **UD-Q4_K_XL: swapped** (`a890a0e1...`, 25,096,552,544 bytes). Trunk view and pack rebuilt with
  `setup.qwen4_gguf_prepare`, old files deleted. Tool calls 3/3. GPU 1 alone, engine 0.1.94, code 251 / 239 / 228
  and essay 176 / 169 / 153 at 2k / 52k / 128k, against 254 / 255 / 219 and 160 / 159 / 151 on the old file (one run
  each). Strata's setup still pins the 2026-12-07 file, so a `setup.py --family qwen4-35b-a3b` run may fetch it again.
- **UD-Q8_K_XL: not swapped.** Strata 0.1.94 cannot load it: `native head: expected a natively supported
  output.weight`. The new file stores 224 tensors as BF16 that were Q8_0, `output.weight` and `token_embd.weight`
  among them. The two Q8 sizes stay on the previous file (tool calls 3/3 on both after putting it back).
  Upstream fixed it the same day (`2a06cbcab`, "serve BF16 output.weight as Q8_0", in the v0.2.46 source), but the
  signed feed's newest Windows CUDA engines, 0.1.97 (main and Qwen4), were built from a commit before the fix, so the
  swap waits for a later engine.

### Qwen4 with three slots (measured 2026-12-10)

The size kept is `qwen4-35b-a3b-q8-par3` (below). `qwen4-35b-a3b-swift-q8-par3` (added 2026-12-13) is the same
config on the Swift Q8_K_XL files ([Swift Qwen4 Q8_K_XL](#swift-qwen4-q8_k_xl-measured-2026-12-11)), measured on 2026-12-17 at the end of this section. Through the front door three streams run side by side at a median 57
tok/s each, 174 total, first tokens after 1.1-3.4 s (one round, `logs\bench-concurrent-c3-door.jsonl`; 62 and 189
direct on :8411).

`qwen4-35b-a3b-q4-split-par3` (a trial size, deleted 2026-12-10 when Paul picked Q8 with 3 slots, below) served three conversations at once, each with its own 262,144-token context: UD-Q4_K_XL on both GPUs (`"layer_split": "20"`), `--batch 3`, `--batch-groups 1`, `"env": {"STRATA_BATCH_MTP": "1"}`. All 10,240 experts stay in VRAM (8,620 / 5,742 MiB free after load, 22.8 GB RAM free), tool calls 3/3. The engine's flag is `--batch N`; `--parallel` is refused (`unknown argument`), and `--max-context` is per slot. Strata's launcher drops `--batch-mtp` from a Qwen4 config's `args`, so the drafters per slot come from the environment variable. `"layer_split": "auto"` put only layers 0-7 on GPU 0 and kept 90% of the experts in VRAM.

`python bench-concurrent.py <url> <model> --streams 1,2,3`: 2k-token prompts plus the code task, thinking off, 512 tokens forced, decode tok/s after the first token. Three interleaved rounds per arm, one restart per arm and round, both GPUs undervolted as usual (`logs\bench-concurrent-c2.txt`):

| Arm | 1 stream | 2 streams, each / total | 3 streams, each / total | Time to first token at 3 |
|---|---|---|---|---|
| default | 229 | 100 / 199 | 79 / 237 | 1.1 s |
| `STRATA_BATCH_MTP=1` (kept) | 228 | 121 / 241 | 85 / 259 | 1.2 s |
| `STRATA_PIPED_CONCURRENT=1` | 222 | 100 / 199 | 79 / 237 | 1.2 s |
| Q8 with 3 slots, default (one round) | 178 | 76 / 153 | 60 / 183 | 2.1 s |

- **`STRATA_PIPED_CONCURRENT=1` does nothing here:** the engine turns it off "beside an expert source that stages its blobs", which a GGUF read in place is (both Qwen4 builds).
- **One request alone loses nothing:** `bench-depth.ps1 -Depth 2000` on the kept arm gives code 223 / essay 179 net tok/s, against 200 / 160 on the single-card Q4 size.
- **A long prompt slows the others but does not stop them.** Two writers decoding while a third request reads a 50k-token prompt (`--reader`, `logs\bench-concurrent-c2-reader.txt`, 3 rounds): the read takes 18.0 s, the writers average 43.5 tok/s during it and their longest pause is 1.1 s (the slots decode between the prompt's 4,096-token chunks for half a chunk's time). `STRATA_BATCH_DECODE_SHARE=2.0` gives the writers 88 tok/s during the read but doubles the read to 35.4 s, so it stays at the default.
- **Q8 with 3 slots** (`qwen4-35b-a3b-q8-par3`), as C1 built it, holds 9,570 of 10,240 experts in VRAM. Alone it runs at the solo Q8 size's speed (178 against 179-183); three streams run 23% slower per stream than the Q4 split (one round).

#### Q8 with every expert in VRAM (measured 2026-12-10)

Four changes to the Q8 config put all 10,240 experts in VRAM at 3 × 262,144 (2,066 / 752 MiB VRAM free, 26.8 GB RAM free, no LOW line). `qwen4-35b-a3b-q8-par3` carries the first and fourth, and keeps the picture reader on the GPU, pinned to GPU 1, with the reserve back at 1728 (below), because BoxelBuilder sends many screenshots:

- `--kv-resident 20480` (the engine's minimum, from 32768): each slot session takes 0.36 GiB per card instead of 0.42.
- **The picture reader on the CPU** (`"vision"."gpu": false`). On the GPU, strata-vision takes 1,014 MiB on GPU 1. A 1080p screenshot then takes 39.3 s instead of ~4 s (23/24 codes read, as on the GPU).
- `--vram-reserve-later-mib 400` (from 1728). In a split it is GPU 1's reserve, and at 1728 it held the room the picture reader used.
- `"layer_split": "20"`. With GPU 1 freed, auto moved a layer there and left GPU 0 256 experts short.

Experts in VRAM, one start each (3 slots of 262,144 unless the row says otherwise):

| Config | Experts in VRAM |
|---|---|
| C1's Q8 config | 9,570 |
| 2 slots | 9,842 |
| 2 slots, `--kv-resident 20480` | 9,967 |
| 3 slots, 131,072 each | 9,858 |
| 2 slots, 524,288 each | 9,414 |
| all four changes | 10,240 |
| all four, 2 slots of 393,216 | 10,240 |
| all four, 2 slots of 524,288 (reserve 640) | 10,094 |

A shorter context helps less than it looks: the K/V streams from RAM, but each slot session's VRAM grows with `--max-context` (0.31 / 0.42 / 0.64 GiB per card at 128K / 256K / 512K). GPU 0's room also moves with what the desktop holds: the solo Q8 1M size held 9,963 on its last start that day.

`bench-concurrent.py`, three interleaved rounds per arm, one restart per arm and round, both GPUs undervolted (`logs\bench-concurrent-c4.txt`):

| Arm | 1 stream | 2 streams, each | 3 streams, each / total | Writers during a 50k read: mean, longest pause |
|---|---|---|---|---|
| Q4 split, 3 slots (kept in C2) | 228 | 121 | 85 / 259 | 43.5 tok/s, 1.1 s |
| Q8, 3 slots | 202 | 88 | 66 / 199 | 22.2 tok/s, 1.2 s |
| Q8, 3 slots, `STRATA_BATCH_MTP=1` (10,224 experts) | 188 | 98 | 70 / 213 | 27.4 tok/s, 1.2 s |
| Q8, 2 slots of 393,216 | 200 | 106 | - | 1.2 tok/s, 8.7 s |
| Q8, 2 slots of 393,216, `STRATA_BATCH_MTP=1` | 205 | 100 | - | - |

- **On 2 slots a long prompt nearly stops the other conversation:** one writer beside a 50k read (3 rounds) gets 1.2 tok/s and waits up to 8.7 s. With 2 writers the reader gets no slot until one finishes, so that row measures nothing.
- Q8 at 3 slots, tool calls 3/3.

**The picture reader on the GPU (the config as it stands).** `"vision": {"gpu": true, "cuda_device": 1}`, `--vram-reserve-later-mib 1728` (the reader's room on GPU 1), the other two changes kept: 9,851 of 10,240 experts in VRAM (GPU 0 all 5,120), 2,080 / 906 MiB free, a 1080p screenshot in 4.2 s (23/24 codes) against 39-42 s on the CPU. One start, 3 rounds, not interleaved with the CPU arm it is set beside (`logs\bench-concurrent-c4.txt`, arm `q8x3-gpuvis1`):

| Arm | 1 stream | 2 streams, each | 3 streams, each / total | Writers during a 50k read |
|---|---|---|---|---|
| Q8, 3 slots, reader on GPU 1 | 187 | 82 | 62 / 189 | 21.5 tok/s, 1.3 s |
| Q8, 3 slots, reader on the CPU (above) | 202 | 88 | 66 / 199 | 22.2 tok/s, 1.2 s |

- **Pin the reader to a card.** Without `cuda_device` it started on GPU 0 in one of four starts, which took GPU 0's expert cache down to 4,878 and its free VRAM to 1,510 MiB (the solo Q8 config `strata-qwen4-35b-a3b-custom-ud-q8-k-xl.json` does not pin it either).
- **The on-demand reader does not work on a split.** `"elastic": true` with `"vram_elastic": true` would load the reader only for a picture, with the expert cache giving way while it runs. But on a layer split the engine turns `--vram-elastic` off (`logs\strata.log`: "on a layer split the expert cache cannot make room for the image encoder"), so the reader started on the CPU (41.6 s).

**The Swift weights (measured 2026-12-17).** `qwen4-35b-a3b-swift-q8-par3` as installed, DFlash2, engine 0.1.79, one
start, 3 rounds (`logs\conv-cache\concurrent-swift-par3.txt`):

| 1 stream | 2 streams, each / total | 3 streams, each / total | Writers during a 50k read |
|---|---|---|---|
| 194 | 101 / 202 | 74 / 216 | 27.1 tok/s, 1.2 s |

That is close to the Unsloth weights on DFlash2 (207-213, 185-196 total, 214-226 total), 7% lower on one stream. 9,996 of 10,240 experts sit
in VRAM, tool calls 3/3, and the 1080p screenshot read 23/24 codes in 3.3 s, then 1.2 s. GPU 1 is the tight card: by
`nvidia-smi`, 1,146 MiB free after load and 520 MiB after the benches, with no slowdown. The engine's own figure at load
(`VRAM free with everything loaded`) was 636 MiB, with no LOW line.

### Qwen4 Q6_K_XL with 3 slots and room on GPU 0 (measured 2026-12-18)

`qwen4-35b-a3b-q6-par3` (tray: *Qwen4 35B-A3B UD-Q6_K_XL, 3 slots, room on GPU 0*) is the 3-slot size to run beside
Godot or BoxelBuilder's `gl` tests. It is the Q8 3-slot config on Unsloth's UD-Q6_K_XL weights, with
`--max-context 393216`: three conversations of 384K each, picture reader pinned to GPU 1, DFlash2 drafting. The room on
GPU 0 comes from smaller weights, not from a reserve that pushes experts to the CPU: all 10,240 experts stay in VRAM,
so another program loading the CPU should matter little (an expectation: no run here loaded the CPU). In Strata's own probe against BF16 the two quants are close: 97.83% same
top token for Q6_K_XL, 97.97% for Q8_K_XL.

Free VRAM by `nvidia-smi`, with the desktop itself holding 1.6 GB of GPU 0:

| State | GPU 0 free | GPU 1 free |
|---|---|---|
| After load | 4,207-4,243 MiB | 3,230 MiB |
| After a 122k-token request | 4,207 MiB | 3,200 MiB |
| Three prompts of 382k-387k tokens at once (lowest) | 4,129 MiB | 3,132 MiB |
| After the concurrency bench (lowest) | 3,755 MiB | 2,752 MiB |
| Same, with another program holding 2,560 MiB of GPU 0 | 973 MiB | 2,752 MiB |
| 3 slots of 524,288, after load (not kept) | 3,583 MiB | 2,606 MiB |
| Q8 with 3 slots, after load / lowest in the bench | 1,565 / 941 MiB | 1,146 / 524 MiB |

`bench-concurrent.py` against the Q8 3-slot size: engine 0.1.79, both GPUs undervolted as usual, three restarts per arm,
interleaved, 3 rounds per restart, medians (`logs\bench-concurrent-q6par3.txt` and `-reader.txt`, driver
`logs\q6_par3_ab.sh`). The last column is two writers while a third request reads 50k tokens, one round per restart.

| Arm | 1 stream | 2 streams, each / total | 3 streams, each / total | Time to first token at 3 | Writers during a 50k read: mean, longest pause |
|---|---|---|---|---|---|
| Q6_K_XL, 3 slots of 393,216 | 218 | 106 / 212 | 82 / 237 | 1.2 s | 39.6 tok/s, 1.1 s |
| Q8_K_XL, 3 slots of 262,144 (9,937 experts in VRAM) | 202 | 96 / 192 | 72 / 215 | 1.9 s | 27.9 tok/s, 1.2 s |

- **Another program on GPU 0 costs about 1%.** One stream with `logs\hold_vram.py` holding 2,560 MiB of GPU 0, rewritten
  10 times a second as a viewport would: 217 tok/s against 220 without it, 9 alternating pairs over three starts
  (`logs\bench-concurrent-q6par3-hold.txt`). Strata's log warns at that point that under 1,024 MiB is free. Nothing
  slowed, but there is no room for much more than that.
- **Long context.** The hidden code was found at 386,630 tokens (81 s), and in all three of the simultaneous prompts
  above (answered after 87, 220 and 351 s). 24.2 GB of RAM stayed free.
- Tool calls 3/3, and the 1080p screenshot read 23/24 codes in 3.9 s, then 2.0 s. No LOW line.
- **The start log's `past the model's trained context of 262144` warning is wrong for Qwen4** (the GGUF says
  1,048,576), as on the 1M sizes.
- Files: `F:\AI\Strata-data\models\qwen4-ud-q6_k_xl` holds the trunk view `trunk40-UD-Q6_K_XL.gguf` (29.5 GB) and hardlinks
  shard 2, `mmproj-BF16.gguf` and `mtp-rt` from `qwen4-ud-q8_k_xl`. Shard 1 (30.5 GB), from which Strata's
  `setup.qwen4_gguf_prepare` made the view and the pack, was deleted once a load had worked.
- A game with the Godot editor and Firefox open stays playable while the model writes (Paul's check, 2026-12-18; no
  frame rate recorded). GPU 0 still runs layers 0-19.

### Swift Qwen4 Q8_K_XL (measured 2026-12-11)

[ukisai/Swift-Qwen4-35B-A3B-GGUF](https://huggingface.co/ukisai/Swift-Qwen4-35B-A3B-GGUF) is ukisai's fine-tune of
Qwen4-35B-A3B (the maker of Swift 1.5 and Swift Inkling), trained to think less. Its page claims, on BF16 at `xhigh`,
48% fewer thinking tokens (mean; 54% median) on Terminal-Bench 2.1 with the score going from 70.1 to 77.1, and
LiveCodeBench from 65.0 to 72.2. Those are ukisai's own runs, mostly long agent trials (~65k thinking tokens per trial).

**Installed as size `qwen4-35b-a3b-custom-swift-q8-k-xl`** (tray: *Swift Qwen4 35B-A3B Q8_K_XL*), set up exactly like
the UD-Q8_K_XL config: both GPUs, 1M, picture reader on the GPU, model id `qwen4-35b-a3b-ud-q4_k_xl`.

- **Same files as Unsloth's but for the weights.** The quants are Unsloth's recipe on Swift's weights: Strata's
  `tools\qwen4_intake.py` gives the same verdict, tensor layout and chat template as the installed Unsloth file, the
  trunk view is 128 bytes off Unsloth's, and shard 2 (the 21.8 GB PLE table) is byte-identical (same SHA-256), so only
  shard 1 (40.5 GB) was downloaded. `F:\AI\Strata-data\models\swift-qwen4-q8_k_xl` hardlinks shard 2,
  `mmproj-BF16.gguf` and `mtp-rt` from `qwen4-ud-q8_k_xl`. The drafter is the base model's 2026-12-07 one, which is what
  Swift's GGUF carries as well.
- **Setup:** `setup.py --family qwen4-35b-a3b --model UD-Q4_K_XL --gguf-dir <folder> --gguf-file shard1=<file>
  --gguf-file shard2=<file> --gguf-file mmproj=<file> --prepared-beside-files --custom-label "Swift Q8_K_XL" --gpus 0,1
  --context 1048576 --kv int8 --effort high --vision yes --port 8411 --no-browser --yes --no-start`, then the
  UD-Q8_K_XL config's keys copied over with the paths changed. Without `--gguf-file` setup looks for Unsloth's file
  names. **The same run updated the Qwen4 engine from 0.1.76 to 0.1.77** (setup's step 4, with a test start); the
  other three Qwen4 configs' `vision.exe` was moved to the 0.1.77 folder after the bench.

Engine 0.1.77, both GPUs undervolted as usual, memory saver off. Net tok/s from `bench-depth.ps1 -Depth 2000,52000`,
thinking off, three interleaved rounds per arm, a restart before each, medians of the three round medians
(`logs\swift-ab-index.txt` lists the files; driver `logs\swift_q8_ab.sh`):

| Size | Code 2k / 52k | Essay 2k / 52k | Acceptance code / essay |
|---|---|---|---|
| UD-Q8_K_XL (Unsloth) | 192.5 / 176.9 | 152.1 / 137.9 | 0.79-0.81 / 0.52-0.55 |
| Swift Q8_K_XL | 190.4 / 181.3 | 148.0 / 139.4 | 0.78-0.81 / 0.52-0.56 |

**Decode is the same.** Swift's 2k essay is 3% lower in every round (147-149 against 151-153), the rest overlaps.

Thinking, `bench-thinking.ps1 -Arms off -Effort high` (50 tasks: 20 HumanEval, 30 MATH level 4-5; for Qwen4 `high` is
one level below the top, `xhigh`, which Swift was trained at, so this undersells it), one sample per task
and arm (`logs\bench-thinking-20261211-1703` Swift, `-1709` Unsloth):

| Size | Code pass | Code thinking, median / sum | Math pass | Math thinking, median / sum | Request time, sum |
|---|---|---|---|---|---|
| UD-Q8_K_XL | 20/20 | 93 / 16,139 | 28/30 | 438 / 29,763 | 341 s |
| Swift Q8_K_XL | 18/20 | 64 / 4,584 | 30/30 | 348 / 30,124 | 277 s |

- **These tasks are too short to test the claim** of about half the thinking on long agent tasks. Both models think a few hundred tokens a task; Swift's median is
  20-30% shorter (shorter on 32 of 50 tasks) and the totals are equal on math. Code's total is one task: HumanEval/32
  took Unsloth 13,900 tokens (pass) and Swift 1,230 (fail). Both passed 48 of 50, with different misses; one sample
  is not a quality verdict.
- **Checks on Swift:** no VRAM LOW line (1,472 / 1,810 MiB free with everything loaded), tool calls 3/3, screenshot
  23/24 codes (3.9 s first, 1.5 s after), needle found at 798,299 tokens (253 s).
- Unsloth Q8 on 0.1.77 against 0.1.76 (one round on 2026-12-07): code 192.5 / 176.9 against 182.7 / 176.4, essay
  152.1 / 137.9 against 146.5 / 139.8.

### Abliterated Qwen4 Q8_K_XL (measured 2026-12-13)

[SC117/Qwen4-35B-A3B-abliterated-UD-GGUF](https://huggingface.co/SC117/Qwen4-35B-A3B-abliterated-UD-GGUF) is
Unsloth's UD-Q8_K_XL with refusals edited out of layers 8-33 (rank-2 abliteration of the residual write projections,
requantized with Unsloth's imatrix). Its page reports, from SC117's own 100-prompt runs, refusals falling from 99% to
10% with thinking off and from 97% to 5% at high, and a KL divergence from the official file of 0.037. A backup for when
the stock Qwen4 refuses, not a daily driver.

**Installed as size `qwen4-35b-a3b-custom-abliterated-q8-k-xl`** (tray: *Abliterated Qwen4 35B-A3B Q8_K_XL*, tagged
no refusals), set up like the Swift Q8 config: both GPUs, 1M, picture reader on the GPU, model id
`qwen4-35b-a3b-ud-q4_k_xl`.

- **GGUF, not SC117's `.strata` packs.** Their native-pack repo warns that `.strata` packs read prompts noticeably
  slower than GGUF in Strata, an upstream format issue that affects the official packs too.
- **Only shard 1 (40.5 GB) was downloaded.** Shard 2 is byte-identical to Unsloth's (SHA-256 checked), so
  `F:\AI\Strata-data\models\abliterated-qwen4-q8_k_xl` hardlinks it, `mmproj-BF16.gguf` and `mtp-rt` from
  `qwen4-ud-q8_k_xl`; the expert profile is a copy. SC117 synced the MTP layer to Qwen's 2026-12-07 weights, the ones
  our `mtp-rt` is built from.
- **No setup run.** Setup's engine check would test-start a model, so the trunk view and pack were made by calling
  `setup.qwen4_gguf_prepare` (CPU only), and the config is the Swift Q8 one with the paths changed.
- **First start** (engine 0.1.77, both GPUs undervolted, `logs\workbench-ab-index.txt`): no LOW line, 1,472 / 1,870 MiB
  VRAM free with everything loaded, 97% of experts in VRAM, as the stock Q8; tool calls 3/3; screenshot 23/24 codes twice
  (5.3 s, 3.0 s). `bench-depth.ps1 -Depth 2000,52000`, thinking off, one round: code 175.9 / 166.5, essay 146.2 / 134.5
  net tok/s, inside the stock Q8's spread the same afternoon (code 176.0-191.1 at 2k).

### Room on GPU 0 for Blender or Godot (measured 2026-12-13)

The question: the most accurate Qwen4 that leaves GPU 0 (the desktop card, where Blender's and Godot's viewports draw)
real room. A stand-in program (`logs\hold_vram.py`) held N MiB on GPU 0 and rewrote it 10 times a second, as a viewport
touches its buffers; an allocation written once and left idle is paged out by WDDM and proves nothing (with one, the
stock Q8 kept full speed under a 3 GiB hold). Net tok/s from `bench-depth.ps1 -Depth 2000`, code / essay, one run each
(`logs\workbench-hold-index.txt`); engine 0.1.77, both GPUs undervolted.

| Config | Nothing held | 3 GiB held | 5 GiB held | 8 GiB held |
|---|---|---|---|---|
| Solo Q8_K_XL, both GPUs | 188.5 / 148.7 | 71.7 / 56.4 | 41.1 / 144.6 | |
| Q8 with `--vram-reserve-mib 6144`, reader on GPU 1 (meant as GPU 0's reserve; it is GPU 1's, see the correction) | 160.9 / 127.6 | 61.5 / 50.9 | 39.1 / 136.3 | |
| Q8_K_XL on GPU 1 alone, reader on the CPU | 60.8 / 86.0 | | 60.0 / 78.1 | 62.0 / 84.3 |

- **A larger `--vram-reserve-mib` does not leave room on GPU 0, because it is GPU 1's reserve** (the correction
  below; this bullet first read "a larger GPU 0 reserve does not leave room"). The engine kept 6,144 MiB back while
  sizing the expert cache (3,836 slots instead of 5,120) and reported 3,630 MiB free after load, but `nvidia-smi` showed GPU 0 as full as with the stock
  config (21.9-22.5 GB used either way), and a busy 3 GiB program slowed it as much. It also cost 8-12% with nothing held
  (three interleaved rounds against the stock Q8, medians: code 167.2 / 158.1 against 189.0 / 175.4 at 2k / 52k, essay
  138.4 / 130.2 against 150.1 / 141.2). Not kept.
- **Q8 on GPU 1 alone leaves GPU 0 whole** (349 MiB used, all the desktop's) and does not slow under an 8 GiB busy
  program on GPU 0, but it is a third of the two-card speed (60-62 code, 78-86 essay at 2k; 56.5 / 74.7 at 52k): 40% of
  the experts fit in VRAM. Free RAM after load: 8.8 GB, so a large Blender scene can run the PC short of memory. Tool
  calls 3/3.
- The single-card UD-Q4_K_XL (`qwen4-35b-a3b-ud-q4_k_xl`) leaves GPU 0 the same way at 200 / 160.
- **Correction, 2026-12-14: the reserve row kept its room on GPU 1, not GPU 0**, so the first bullet's conclusion does
  not hold. With `"layer_split": "auto"` the launcher orders the cards `1,0` (`layer split: card order 1,0 (the faster
  card last ...)` in `logs\wbhold-start-*.txt`), so `--vram-reserve-mib` is GPU 1's reserve and
  `--vram-reserve-later-mib` the desktop card's. The index shows it: GPU 1 at 20,183 MiB used against 22,341 for the
  stock Q8, GPU 0 unchanged. A reserve on the later card does leave room, measured on Flash-Next
  ([below](#flash-next-iq3_xxs-with-room-on-gpu-0-measured-2026-12-14)); it has not been repeated on Qwen4.

### Flash-Next IQ3_XXS with room on GPU 0 (measured 2026-12-14)

The question: can Flash-Next IQ3_XXS answer while BoxelBuilder's `gl` test tier runs? That tier opens its OpenGL
contexts on GPU 0 only and needs 1.5 GB (`-n 1`) to 2.5 GB (`-n 4`) there; with the stock size loaded a lane saw 265 MiB
free and would not start. **It can: the size `iq3_xxs-gpu0room` leaves about 4.5 GB of GPU 0 free and does not slow
when another program uses 2.5 GiB of it.** It is the stock config with `--vram-reserve-later-mib 7040` (from 1310) and
`"env": {"STRATA_VRAM_FREE": "device"}`, same model id; tray **Strata → Flash-Next IQ3_XXS, room on GPU 0**, or
`start-strata.ps1 -Model iq3_xxs-gpu0room`.

Engine 0.1.73, both GPUs undervolted, 262k context, images on. `nvidia-smi` free on GPU 0 after load, then net tok/s
from `bench-depth.ps1 -Depth 2000`, code / essay, 5 measured runs per cell, one start per row, not interleaved
(`logs\coexist-index.txt`). The hold is `logs\hold_vram.py`: 2,560 MiB on GPU 0, rewritten 10 times a second.

| Config | GPU 0 free after load | Nothing held | 2,560 MiB held | Free RAM |
|---|---|---|---|---|
| Stock `iq3_xxs` | 1,791 MiB | 153.5 / 111.3 | 62.9 / 46.3 | 30.2 GB |
| `--vram-reserve-mib 4416` (GPU 1's reserve, see below) | 1,955 MiB | 148.1 / 111.8 | 58.9 / 44.1 | 30.8 GB |
| `--vram-reserve-mib 7040` (GPU 1's again) | 1,851 MiB | 142.6 / 107.7 | 50.5 / 40.3 | 28.7 GB |
| **`--vram-reserve-later-mib 7040`** (`iq3_xxs-gpu0room`) | **4,556 MiB** | **134.9 / 108.3** | **133.3 / 107.5** | 28.4 GB |
| GPU 1 alone (`"gpu": 1`) | 23,955 MiB | 58.6 / 60.9 | 57.6 / 59.7 | 8.0 GB |

- **The later card is the desktop card.** The launcher orders the cards `1,0` under `"layer_split": "auto"` (the
  faster card last), so the engine's CUDA0 is `nvidia-smi`'s GPU 1 and `--vram-reserve-mib` is its reserve. The two
  rows that raised it freed GPU 1 (4,102 MiB free against 2,018) and left GPU 0 as full as the stock size.
- **A card with room keeps its own prompt buffers**, 3.02 GiB at the 8,192-token chunk, where the stock size borrows
  expert-cache slots for them (`CUDA1 keeps its own prompt buffers (3.02 GiB of 7.40 GiB free): no loan`). So of the
  7,040 MiB reserve about 4 GB stays free (`CUDA1: 4096 MiB of VRAM free with everything loaded`), and GPU 0's expert
  cache falls from 15.56 to 10.12 GiB (8,606 to 5,510 slots; GPU 1 keeps 16.25 GiB). That is the 12% on code, a
  figure from one run per config and so an estimate.
- **`STRATA_VRAM_FREE=device`** makes the engine size the caches from the whole card's free memory (NVML) and not
  from CUDA's figure, which leaves out other programs, so what the desktop holds at load comes out of the cache and not
  out of the room. Not measured apart from the reserve.
- **GPU 1 alone** leaves GPU 0 untouched and is as fast with the hold as without, at 38% of the stock code speed and
  55% on prose: 29% of the expert slots fit in VRAM. Its RAM copy is 38.66 GiB, because 6,405 of the 7,200 cache slots
  are lent to the prompt path and keep their experts in RAM too; page-locking was refused and 8.0 GB of RAM stayed
  free, which the `gl` tier's workers (4.5-7.8 GB) would nearly use up. Not installed.
- **`"vram_elastic"` was not tried:** engine 0.1.73 refuses it with `--resident-experts` (`VRAM: not with the resident
  low-RAM mode`), and without that flag the stock size leaves about 7.5 GB of RAM free.
- **The answers are the same model's.** Weights, quantization and sampling are unchanged; an expert outside the cache
  is computed on the CPU, which rounds differently. One greedy request (`logs\coexist\probe.json`, temperature 0),
  taken twice per start: the stock size's two answers part after 222 characters and so do this size's two (221), as
  early as answers from different configs do, and all six reach the same result.
- **Tool calls pass and depth costs little** (2026-12-14, `iq3_xxs-gpu0room`, nothing held on GPU 0, 4,532 MiB free
  after load): `test-tool-calls.ps1` 3/3, and `bench-depth.ps1`, net tok/s code / essay, 5 measured runs per cell,
  one start, so an estimate (`logs\bench-depth-20261214-2009.txt`): 141.3 / 107.7 at 2k, 138.0 / 104.8 at 52k,
  129.5 / 98.7 at 128k. No errors, and GPU 0 stayed at about 19.8 GiB used at every depth.
- Not run: the real `gl` tier beside it.

### Conversation cache back on (measured 2026-12-17)

A one-slot Strata size keeps one conversation. When an agent and its subagent take turns, each request evicts the other's
prompt, and the next one reads its whole history again. `--conversation-cache-mib N` parks the outgoing conversation in
RAM instead. It had been `0` in every config since [engine 0.1.55](#engine-0155-strata-029-measured-2026-11-01), which
copied each conversation after every long reply.

**Kept since 2026-12-17: `--conversation-cache-mib 12288` and `--conversation-cache-min-free-mib 6144` on seven
of the eight one-slot sizes** (Swift, both IQ3_XXS sizes, the four one-slot Qwen4 sizes). Flash-Next UD-Q4_K_XL stays at
`0` (about 4 GB of RAM free), and so do the three 3-slot sizes, whose slots already hold a conversation each.

`bench-alternate.py`: two conversations of 115k and 70k tokens take turns, 4 requests each, ~1.5k new tokens per turn,
thinking off, 400-token replies. Both GPUs undervolted as usual, engine 0.1.73 (Qwen4: 0.1.79), one start per row, RAM
sampled five times a second. The arms were not interleaved: off ran once, then on once, so the waits are far outside any
noise but the totals and free RAM are single runs. Waits are to the first token of a returning turn, median of 3
(`logs\conv-cache\index.txt`):

| Size | Wait, cache off (115k / 70k) | Wait, cache on | All 8 requests, off / on | Lowest free RAM, off / on |
|---|---|---|---|---|
| `iq3_xxs-gpu0room` | 38.1 / 24.4 s | 1.9 / 1.7 s | 273 / 99 s | 22.8 / 19.1 GiB |
| `iq3_xxs` | 31.9 / 20.2 s | 1.6 / 1.4 s | 234 / 84 s | 26.6 / 22.0 GiB |
| `swift-iq3_s` | 39.5 / 25.3 s | 2.8 / 2.4 s | 340 / 161 s | 16.6 / 12.2 GiB |
| Swift Qwen4 Q8_K_XL | 23.0 / 13.6 s | 1.4 / 1.2 s | 164 / 66 s | 26.0 / 23.1 GiB |
| Qwen4 UD-Q8_K_XL | not run | 1.3 / 1.2 s | - / 65 s | - / 23.0 GiB |
| Qwen4 abliterated Q8_K_XL | not run | 1.4 / 1.2 s | - / 64 s | - / 23.1 GiB |
| Qwen4 UD-Q4_K_XL (GPU 1 alone) | not run | 1.4 / 1.3 s | - / 90 s | - / 12.9 GiB |

- **A returning turn re-reads only what is new:** 98-99% of its prompt came from the cache in every row; with the cache
  off, none of it did. Restoring takes 0.2-0.35 s on Flash-Next (0.6 s at 250k) and 0.1-0.2 s on Qwen4; the rest of the wait is the new
  tokens and parking the other conversation (0.25 s when most of its copy is reused, 0.8-1.2 s the first time).
- **One conversation alone pays nothing now.** The engine parks only when another conversation arrives, not after each
  reply. On `iq3_xxs-gpu0room`, three interleaved rounds, a growing 115k conversation waits 1.2 s per turn either way,
  and `bench-depth.ps1` gives the same speed (net tok/s, code / essay, cache on against off): 130 / 101 against 129 /
  101 at 52k, 126 / 98 against 125 / 98 at 128k.
- **Two conversations at the full context fit.** 245k + 245k: waits of 3.2 / 2.2 s on `iq3_xxs-gpu0room`, 2.9 / 2.0 s on
  `iq3_xxs` and 3.9 / 3.0 s on Swift, where a re-read takes about 130 s. Lowest free RAM depends on what the cache already holds: 16.4 GiB
  (`iq3_xxs-gpu0room`) and 9.0 (Swift) on a fresh start, but 12.4, 15.7 (`iq3_xxs`) and 6.3 once earlier conversations
  had filled part of its 12 GiB, so plan on the second set. The second set ran on the engine's default floor, not 6,144. A
  parked conversation takes about 2.5 GiB at 115k tokens and 4.3-4.8 GiB at 250k on Flash-Next, 1.7-1.9 GiB at 115k on
  Qwen4.
- **Also run on `iq3_xxs-gpu0room`:** an agent with three 40k subagents (4 conversations, waits 1.4-1.7 s), 155k + 186k
  (2.0 / 2.1 s), and 115k + 70k with thinking on, the reasoning dropped from the history (2.5 / 3.3 s, at most 3.5k
  tokens re-read). On Swift Qwen4, 300k + 200k came back in 2.6 / 1.6 s.
- **The 6,144 MiB floor protects the PC when other programs need the RAM.** The engine's default is 2,560. Below the floor
  it does not park: the log says `skip parking (physical RAM admission; ...)` and the next turn reads its prompt as if
  the cache were off. Checked by starting both engines with a floor of 23,000-25,000 MiB; requests were answered
  normally. No run skipped at 6,144.
- **VRAM is untouched:** `VRAM free with everything loaded` is the same with the cache on and off (1,508 MiB on GPU 1, and
  3,940-4,038 MiB on GPU 0 in either arm for `iq3_xxs-gpu0room`).
- It keeps histories; it does not add a slot. Two requests at once still queue.
- The Qwen4 sizes' `component:strata-q4-lite` runs the `strata.exe` in its component folder, which parks like the
  Flash-Next engine; `strata-q4-lite.exe` beside it lacks the floor's flag and is not what runs.

## ninfer-3090 (measured 2026-10-18)

ninfer-3090 is a third engine: a Windows build of ninfer for RTX 3090s, installed in `F:\AI\ninfer-3090` with its own `.ninfer` weights (not GGUF) and one GPU per model. Don-Chad's v0.16.1 and ashalliants's v0.17.1 (both measured below) were deleted on 2026-11-23. Installed there now: only ninfer-all, the successor of ashalliants's v0.18.0 (added 2026-11-12, [below](#ashalliants-v0180-on-windows-measured-2026-11-12), since deleted) (`$InklingBuild`; [below](#inkling-2-mini-measured-2026-11-21)). From 2026-12-06 `start-ninfer.ps1` ran Qwen3.8-27B on ninfer-all at 262K ([below](#qwen38-27b-on-ninfer-all-2026-12-062-measured-2026-12-06)). **That profile, `qwen38-27b`, was removed on 2026-12-14** (Paul's call): the single-card Qwen4 Q4 on Strata uses the same GPU and beats it (235 / 163 tok/s code / prose against 201 / 98 on ninfer-all 2026-12-14.6, [below](#ninfer-all-2026-12-146-measured-2026-12-14), with images and 1M context); 19 GB of weights and a 5.4 GB context cache were freed. Its measurements below stay as records. ninfer now serves only [Inkling 2 Mini](#inkling-2-mini-measured-2026-11-21). Nothing starts it at login.

**Start it** from the tray (**ninfer → Swift Inkling 2 Mini on GPU 1**) or with `F:\AI\llama-serve\start-ninfer.ps1`; stop it with **Stop ninfer** or `stop-ninfer.ps1`. Only one engine holds the GPUs at a time:

- Starting ninfer stops Strata and the router. Unloading the router's model is not enough: any request from Pi or VS Code would load a two-GPU preset onto GPU 1 beside ninfer, and both would slow down. While ninfer runs, the router's clients get no answer.
- Starting the router (`start-router.ps1`, or the tray's **Router → Start router (stops ninfer)**) or Strata (`start-strata.ps1`) stops ninfer first.
- When the tray stopped the router for ninfer, it starts the router again once ninfer stops, whether from the menu or because ninfer exited by itself. A tray restarted while ninfer runs adopts it, but leaves the router stopped after **Stop ninfer**; use **Start router**.

The script sets `CUDA_DEVICE_ORDER=PCI_BUS_ID`, `CUDA_VISIBLE_DEVICES=1` (`0,1` for a two-GPU profile), `NINFER_PORT=8412` (the default, 8080, belongs to signal-cli), `NINFER_GRAFTS=off` (stops the downloader from fetching a private graft through the Hugging Face login) and `NINFER_MODEL_DIR`, for its own process only, and logs to `logs\ninfer.log` (the previous run's in `ninfer.prev.log`). The server is ready in 10-15 s (`/health` answers 200), speaks the OpenAI API at `http://127.0.0.1:8412/v1`, and returns llama.cpp-style `timings`, so `bench-depth.ps1 -BaseUrl http://127.0.0.1:8412` works unchanged.

`bench-depth.ps1`, thinking off, 5 measured runs per cell, one round each, not interleaved (a second, swapped round was cut short when the PC was needed), so read it as an estimate. Net t/s:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k |
|---|---|---|
| Router `qwen3.8-27b-dflash2` | 81 / 63 / 52 | 50 / 41 / 33 |
| ninfer `qwen38-27b` | 204 / 171 / 146 | 100 / 89 / 76 |

The two rows are not the same model file:

| | Router | ninfer |
|---|---|---|
| Weights | UD-Q5_K_XL GGUF, 2 GPUs | ~4-bit conversion, 17.2 GiB, GPU 1 alone |
| KV cache | q8_0, 262k context | rk4v4 (4-bit keys), up to 188k context |
| Drafter | DFlash2, 4 draft tokens | DFlash2, 7 draft tokens, plus n-gram copying |
| Sampling | preset: temp 1.0, top-p 0.95, top-k 20 | the model's registered preset, with `run.bat`'s guard of min-p 0.03 and presence penalty 0.5 |

- **No quality comparison was run.** The speed gap is real, but part of it is a smaller quantization on one card.
- **Replies that stop on their own** (3 coding and explanation prompts, 2 measured runs each, ninfer only): median 153 t/s, range 129-202. `bench-depth.ps1` forces full-length replies, which can help n-gram drafting; the router was not rerun this way.
- **Tool calls:** `test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8412` passed 5/5, at 1-4 s per run. The router presets think by default, so this is not a like-for-like timing.
- **Flash-Next (`qwen38-flash-next`) does not start.** It must pin 34.7 GiB of host memory, which Windows maps into the GPU's address space, and the allocation fails with `cudaErrorMemoryAllocation` (it reported 18.9 GiB free) with `CUDA_VISIBLE_DEVICES` set to 1 and again to 0, with 47.6 GiB of RAM free. Its release notes say Flash-Next was not part of their benchmark.
- **Not tested:** images, long sessions, a client talking to it (Pi, Hermes, VS Code).

**Cleanup and upstream status (checked 2026-11-01).** The Flash-Next conversion (29.8 GB), its `.ngram` companion (27.1 GB), an 8.4 GB partial download and `_download\ninfer.zip` (1.1 GB) were deleted. Kept: the engine folder and `models\qwen3_8_27b.ninfer` (17.7 GB). The newest release on Don-Chad/ninfer-3090 is still v0.16.1 (2026-10-16), but the repo had commits on 2026-10-31 (an optional Studio web dashboard) with no new Windows build.

**Where the code comes from (checked 2026-11-01 against GitHub and the installed binary).** Don-Chad's v0.16.1 (`BUILD_INFO.json`: source commit `8d509ae`) is ashalliants/ninfer-3090 at `931bd49b` (2026-10-15), adopted whole, plus MSVC/CUDA 13 fixes, and it was run on a 3090 before release. On GitHub ashalliants/ninfer-3090 is a fork *of* Don-Chad's repo (made 2026-08-29), but its code has since run far ahead, and Don-Chad's adoption commit `1418aca` (2026-10-16) copied it back whole. Today ashalliants is where the work happens (490 commits ahead of Don-Chad master on 2026-11-01). It has its own, later v0.16.1 (2026-10-22), then v0.16.2, v0.17.0, v0.17.1 (2026-10-29), v0.17.2 and v0.18.0 (2026-11-12), each with a Windows zip that its notes say was **built on a machine with no NVIDIA GPU and never run**. Those notes call v0.16.0 (2026-10-14) the last ashalliants Windows build run on a card; the installed one is a day newer in code and was run by Don-Chad. Known issues, by build:

- **Single lane by default.** The v0.16.1 notes say several simultaneous requests need a different multi-lane profile, so two clients at once (Pi plus VS Code, or subagents) queue or fail. The router has no such limit.
- **JSON `response_format` garbled** (Don-Chad #36, open; upstream #392): the grammar forbids whitespace. Present in Don-Chad's v0.16.1. Fixed in ashalliants v0.16.1 and later (its PR #335) and upstream (`9822c38`); we said so on Don-Chad #36 on 2026-11-01. Confirmed fixed in ashalliants v0.17.1 on 2026-11-02 (3/3 `json_object` replies parse).
- **`worker crash: target returned a token outside the public token domain`** (upstream #426, closed with no linked fix): one out-of-vocabulary token fails every request and the server exits. Present in Don-Chad's v0.16.1 and ashalliants v0.17.1. We asked ashalliants to port Brontir/NInferno PR #217's fix ([ashalliants/ninfer-3090#410](https://github.com/ashalliants/ninfer-3090/issues/410), 2026-11-01); their PR #412 ("Out-of-vocabulary token ends its request, not the Engine") merged on 2026-11-02 and shipped in v0.17.2, so the installed v0.18.0 has it: the request that hits it fails and the server keeps running. The #426 report saw 7 exits in 27 hours of continuous agent traffic on 4 lanes; a single lane should hit it less often (an estimate).
- **Concurrent same-prefix requests crash the engine** (upstream #414, open): the regression range starts at upstream `48d8d185` (2026-10-14), which Don-Chad's v0.16.1 does not contain and ashalliants v0.16.1+ (so v0.17.1 and the installed v0.18.0) do; still open on 2026-11-12. It needs `--max-concurrency` above 1; the `qwen38-27b` profile (removed 2026-12-14) ran 1. Upstream #434 (stalls until a restart) is not confirmed on any 3090 build.
- **Reasoning effort** (Don-Chad #20, open PR): stale. Don-Chad's v0.16.1 binary accepts all seven values, `none` to `max`.
- Don-Chad #37 (closed, no explanation in the thread): the 27B looped in its thinking at 234k context. Both installed builds have a `--reasoning-loop` flag; untried.
- Models must be converted to ninfer's own `.ninfer` v3 container. It cannot load GGUFs, so a new Qwen3.8 fine-tune (fork #34 asks about Swift 1.5) waits on someone converting it. Our 17.7 GB file is the maintainers' pinned download.
- The release notes say distinct-GPU execution and Flash-Next were not part of their benchmark; they qualified one desktop-attached 3090 at a 16K context cap (116.7 tok/s median decode, 52-token prompts).

### ashalliants v0.17.1 on Windows (measured 2026-11-02)

ashalliants's v0.17.1 Windows zip, which its notes say was built on a machine with no NVIDIA GPU and never run, runs here. It was installed in `F:\AI\ninfer-3090\ninfer-rtx3090-windows-x64-0.17.1-rtx3090` until 2026-11-23 (CUDA 12.8 libraries, against CUDA 13 in Don-Chad's build); the zip's SHA-256 and all 21 inner checksums matched. Launched with the environment `start-ninfer.ps1` now sets, it reaches `/health` 200 in 8-13 s on GPU 1, loads the existing `models\qwen3_8_27b.ninfer` without a download, and starts with the same profile as v0.16.1 (188k context, rk4v4, DFlash2 K=7, 22.1 GiB on the card).

- **Tool calls** 5/5 (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8412 -Model qwen3.8-27b -Runs 5`; with the router stopped, `-Model` is required). **JSON mode** works: 3/3 `json_object` replies parse.
- **Speed is the same as v0.16.1.** `bench-depth.ps1`, thinking off, 3 rounds per build interleaved (0.17.1 first), 5 measured runs per cell; net t/s, median of the three round medians:

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k |
|---|---|---|
| ashalliants v0.17.1 | 198 / 168 / 144 | 98 / 88 / 76 |
| Don-Chad v0.16.1 | 198 / 169 / 138 | 96 / 88 / 75 |

- **Spread:** the round ranges overlap in every cell (128k code: 136-150 against 138-146). Prompt reads are about 1% faster on v0.17.1 at 128k (1,703-1,724 tok/s against 1,684-1,702) with no overlap, too small to matter. Logs: `logs\bench-depth-20261102-1520` to `-1607`, `logs\ninfer-0.17.1-*.log`, `logs\ninfer-0.16.1-r*.log`.
- **`NINFER_<FLAG>` pass-through (#403) works**: `NINFER_PREFILL_STALL_BUDGET_MS=50` and `NINFER_CORS=on` reached `ninfer-serve`'s command line as `--prefill-stall-budget-ms "50" --cors`, and `NINFER_CORS=maybe` stopped the launcher with exit 2 and `NINFER_CORS must be on or off`.
- **`run.bat` prints `FINDSTR: Cannot open >nul` 84 times at every start** (stderr, harmless), and its guard against a double quote in a `NINFER_*` value never fires. Line 864, `set NINFER_%~1 2>nul | findstr /b /c:"NINFER_%~1=" | findstr /c:"\"" >nul`, has two faults: cmd does not read `\"` as an escape, so `>nul` lands inside quotes and becomes a file name for findstr; and in a pipe the left side runs in a child cmd where `2>nul` leaves a trailing space on the name, so `set` matches nothing. Tested in cmd: `2>nul set NINFER_%~1 | findstr /b /c:"NINFER_%~1=" | >nul findstr /c:"\""` catches `a"b`, passes `50`, and prints nothing. Still on ashalliants master `d0ff053`; reported with this run's results as [ashalliants/ninfer-3090#434](https://github.com/ashalliants/ninfer-3090/issues/434) (2026-11-02).
- Not tested: images, streaming, a client (Pi, Hermes, VS Code), long sessions, more than one lane, and the cache fixes the release is about (#401, #404, #405), which need a full Host cache.
- **Which to run** (superseded by [v0.18.0](#ashalliants-v0180-on-windows-measured-2026-11-12)): v0.17.1. Same speed, JSON mode fixed, and the long-prompt stall fix. Neither build has the out-of-vocabulary fix (#412); move to the first release that does.

### ashalliants v0.18.0 on Windows (measured 2026-11-12)

v0.18.0 (2026-11-12) is the first release with both of our reports fixed: the out-of-vocabulary crash (#412, shipped in v0.17.2: the request that hits it gets HTTP 500 `numerical_failure` and the server keeps running) and the `run.bat` `FINDSTR` noise and dead quote guard (ashalliants/ninfer-3090#434, closed 2026-11-07). As before, its notes say the Windows zip was built on a machine with no NVIDIA GPU and never run. The zip's SHA-256 and all 29 inner checksums matched. It is installed in `F:\AI\ninfer-3090\ninfer-rtx3090-windows-x64-0.18.0-rtx3090`, and `start-ninfer.ps1` no longer filters `FINDSTR` lines (the log had none).

- **Starts** in 14 s (`/health` 200) on GPU 1 with the same profile, now read from `profiles\qwen38-27b-tuned-dflash2.json`: 188k context, rk4v4, DFlash2 K=7. VRAM is unchanged from v0.17.1: the start log says `free 1.40 GiB` for both, and `bench-depth` peaks at 22,136 MiB on GPU 1 for both.
- **Tool calls** 5/5 and **JSON mode** 3/3 (same commands as v0.17.1 above).
- **Speed: one round, within 2% of the v0.17.1 medians** (an estimate). One round of `bench-depth.ps1` (thinking off, 5 measured runs per cell). This was an update check, not an interleaved A/B with 3 rounds per arm, so it rules out a large regression, not a small one. Log: `logs\bench-depth-20261112-1557`.

| | Code 2k / 52k / 128k | Essay 2k / 52k / 128k |
|---|---|---|
| ashalliants v0.18.0 (1 round) | 198 / 170 / 143 | 99 / 86 / 73 |
| ashalliants v0.17.1 (3 rounds) | 198 / 168 / 144 | 98 / 88 / 76 |

- **New Host and Origin check:** with no `--api-key`, a request with a foreign `Origin` header gets 403 (tested). `127.0.0.1` and `localhost` both pass (tested). Per the release notes, other Host names (a LAN alias, a proxy name) are refused unless added with `NINFER_ALLOWED_HOST`; not tested here. `GET /slots` answers again.
- Not tested: images, streaming, a client, and long sessions. The concurrent same-prefix crash (upstream #414) is still open, and the `qwen38-27b` profile still runs one lane.
- **Which to run:** v0.18.0.

### Qwen3.8-27B on ninfer-all 2026-12-06.2 (measured 2026-12-06)

ninfer-all (the engine Inkling runs on, [below](#inkling-2-mini-measured-2026-11-21)) also serves Qwen3.8-27B, and **loads the installed `models\qwen3_8_27b.ninfer` as it is** (18,982,458,624 bytes, from 2026-10-16; its downloader now pins a 20,437,521,664-byte revision, not fetched). Started by hand from its `configs\qwen3.8-27b-dflash2.ini` (rk4v4, DFlash2, `--gdn-state-fp16`) on GPU 1, build `2026-12-06.2`:

- **Context: the full 262,144 tokens fit on one card**, start log `free 624.0 MiB` (`free 622.0 MiB` with `--structured-output`), against v0.18.0's 188K (`run.bat`'s DFlash2 ceiling). The config's own 192,512 leaves 1.77 GiB.
- **Checks at 262K:** the needle (`bench-needle.py`, a code hidden at 37% of a 258,165-token prompt) found in 290 s with GPU 1 peaking at 22,934 MiB, no spill; tool calls 3/3 (twice); JSON mode 3/3 with `--structured-output` (without it the server refuses `response_format` with HTTP 400).
- **The config drafts 5 tokens; v0.18.0's `run.bat` drafts 7.** At 5 code is slower; `--draft-tokens 7` (same memory) closes the gap.
- Two GPUs were not tried: one card already holds the model's full trained context (`n_ctx_train 262144`).

Speed, driver 621.47, GPU 1 undervolted to 1650 MHz, `bench-depth.ps1 -Depth 2000,52000,128000 -Runs 3`, thinking off, default temperature, a fresh start before every round; medians of three round medians, net tok/s. v0.18.0 and ninfer-all with 5 drafts ran interleaved; the three rounds with 7 drafts ran right after them:

| | Context | GPU 1 peak | Code 2k / 52k / 128k | Essay 2k / 52k / 128k |
|---|---|---|---|---|
| v0.18.0 `run.bat qwen38-27b` (DFlash2 K=7) | 188K | 22,134 MiB | 191 / 169 / 143 | 98 / 85 / 74 |
| ninfer-all, K=5 (its config) | 262K | 22,934 MiB | 170 / 146 / 130 | 97 / 87 / 75 |
| **ninfer-all, K=7** | 262K | 22,934 MiB | **192 / 167 / 144** | 93 / 83 / 72 |

The table is rounded. From the unrounded medians (v0.18.0 code 191.4 / 168.9 / 143.3, essay 98.2 / 84.7 / 74.4; K=7 code 191.7 / 167.1 / 143.9, essay 92.6 / 83.1 / 72.4), with 7 drafts ninfer-all gives 39% more context (262,144 against v0.18.0's 188,416) at the same code speed (+0.2%, -1.1%, +0.4%) and slower prose (-5.7%, -1.9%, -2.7%). Round-to-round spread was up to 12% on code at 2k in every arm. Logs: `logs\bench-depth-20261206-{0406,0428,0449}.txt` (v0.18.0), `-{0414,0435,0457}.txt` (K=5), `-{0504,0511,0517}.txt` (K=7).

**Adopted 2026-12-06 (Paul's call):** the plan's bar was no more than 5% lower decode; code meets it, prose at 2k misses it (-5.7%), and 39% more context won. The `qwen38-27b` profile in `ninfer-profiles.json` (removed 2026-12-14, [above](#ninfer-3090-measured-2026-10-18)) then ran ninfer-all with the K=7 flags above (`--config configs\qwen3.8-27b-dflash2.ini --kv-capacity 262144 --draft-tokens 7`, from the build folder, plus `--structured-output`, a prefix cache file and the admin token like the Inkling profiles). It also keeps v0.18.0 `run.bat`'s loop guard, `--min-p 0.03 --presence-penalty 0.5` (the bench above ran without it, with thinking off), and `--default-reasoning-effort xhigh`, the router Qwen3.8 presets' default. `run.bat`'s `--ngram-draft-tokens 15` was not carried over: it was not part of the measured ninfer-all arm. The profile is listed at 262144 in Pi, VS Code chat and opencode (Hermes has no ninfer provider). v0.18.0 stayed installed for rollback until it was deleted.

## Inkling 2 Mini (measured 2026-11-21)

Thinking Machines' Inkling 2 Mini is a looped MoE: 26.4B parameters, 3.4B active per token, and its middle 12 layers run three times with the same weights, so a token passes through 48 layers. It reasons (effort `none` to `max`; `none` still reasons briefly) and reads images. It runs through **ninfer-all** on GPU 1, not through the router: ninfer-all decodes it about twice as fast as llama.cpp, reads prompts about 2.7 times as fast, and holds 256K of context on one card where llama.cpp stops at 64K.

**Start it** from the tray (**Start ninfer → Swift Inkling 2 Mini on GPU 1**) or with `.\start-ninfer.ps1 -Model <profile>`. It shares port 8412 and the start/stop rules of [ninfer-3090](#ninfer-3090-measured-2026-10-18): starting it stops the router and Strata, and stopping it from the tray starts the router again. It answers in about 7-10 s. One profile, with JSON mode and images, answering only under its own model id (ninfer refuses any other name with `model_not_found`):

| Profile (`-Model`) | Model id | Weights | GPUs | Context | Code, net tok/s 2k / 51k |
|---|---|---|---|---|---|
| `inkling2-mini-swift` | `inkling-2-mini-swift` | Swift IQ4_XS, thinks less ([below](#swift-inkling-2-mini-measured-2026-12-03)) | GPU 1 | 352K | 137 / 109 |
| `inkling2-mini-q8`, removed 2026-12-21 | `inkling-2-mini-q8` | UD-Q8_K_XL | both | 672K | 76 / 67 |

Both speeds are ninfer-all 2026-12-06.2's on the MXFP8 cache ([below](#ninfer-all-2026-12-062-measured-2026-12-06); `rk8v4` measured level in one round): Swift the median of three rounds, Q8 one round (an estimate). One round of Swift on the installed `2026-12-07.7` came within 3% of them ([below](#ninfer-all-2026-12-077-measured-2026-12-07)). The Swift id is in Pi (provider `ninfer`), VS Code chat (group **ninfer**) and opencode with this context size. Hermes has no ninfer provider and reaches it through the front door (checked 2026-12-21). Both ran the `rk8v4` cache since 2026-12-06 ([below](#the-rk8v4-cache-on-ninfer-all-more-context-in-the-same-memory-measured-2026-12-06)).

**Removed 2026-12-21** (Paul has no more use for it): the original model's last profile, `inkling2-mini-q8`, with its weights and context cache (45.6 GB). Its measurements below stay as records; only Swift Inkling is installed.

**Removed 2026-12-05** (Paul's call, once [Qwen4-35B-A3B](#qwen4-35b-a3b-on-strata-measured-2026-12-04-and-2026-12-05) held 1M on Strata): the base model's UD-IQ4_XS profiles `inkling2-mini` (GPU 1, 256K, 114 / 94-95 tok/s code) and `inkling2-mini-2gpu` (both GPUs, 768K, 100 / 80), their weights and caches, [Inkling on Strata](#inkling-2-mini-on-strata-measured-2026-11-24), the router's GGUF, and every ninfer-all build but the one in use. The text-only `inkling2-mini-text` (288K, [below](#inkling-2-mini-text-only-on-gpu-1-measured-2026-11-30)) went earlier that day. The measurements below that use those profiles stay as records.

What runs:

- **Engine:** [iamwavecut/ninfer-all](https://github.com/iamwavecut/ninfer-all) release `2026-12-14.6` since 2026-12-14, the Windows CUDA 12.9 package (archive SHA-256 matched), unpacked into `F:\AI\ninfer-3090\ninfer-windows-x64-cuda12.9-sm60-61-70-75-80-86-89-ceb26c31db78` ([below](#ninfer-all-2026-12-146-measured-2026-12-14)); its archive is the only one kept in `F:\AI\ninfer-3090\_download\`. `2026-12-07.7` (`e8dda60`, 2026-12-07 to 2026-12-14) and its archive were deleted after that check. `2026-12-06.2` (`bd95713`, 2026-12-06 to 2026-12-07) and its archive were deleted after the check, as were the earlier releases measured below (`2026-12-03.1`, `2026-12-01.4`, `2026-11-25.3`, `2026-11-23.9`, `2026-11-21.4`) and the unused `2026-12-05.1`. ninfer-all continues the ninfer-3090 line and also serves Qwen3.8-27B; `start-ninfer.ps1` ran Qwen on it from 2026-12-06 until the profile was removed on 2026-12-14 ([above](#qwen38-27b-on-ninfer-all-2026-12-062-measured-2026-12-06)). The release notes of both say their CI does not run inference on a GPU; both run here. For 2026-11-21.4, both archive parts also matched.
- **Weights (deleted 2026-12-05):** `F:\AI\ninfer-3090\models\inkling2-iq4xs-20261124\Inkling-2-Mini-UD-IQ4_XS-ninfer-v3.ninfer` (16.05 GiB, SHA-256 `2edfaa11…`; the 2026-11-21 file in `models\inkling2-iq4xs\` was 15.4 GiB, `a4a1bbfb…`), from [WaveCut/Inkling-2-Mini-UD-IQ4_XS-NInfer-v3](https://huggingface.co/WaveCut/Inkling-2-Mini-UD-IQ4_XS-NInfer-v3): Unsloth's UD-IQ4_XS GGUF blocks unchanged, plus the vision tower and the DSpark drafter.
- **Flags** (`start-ninfer.ps1`): `--max-context 262144 --vision --structured-output`. With them, the start log says `free 536.0 MiB` and GPU 1 holds 23.0 GiB, also with a 259k-token prompt (2026-11-23.9; on 2026-11-25.3 the start log says `free 538.0 MiB` and the bench peaked at 23,040 MiB). The KV cache is MXFP8 (16.5 KiB per token; on 2026-11-21.4 it was F16 only, 32 KiB, and this profile held 128K). DSpark drafting is on by default for one request at a time. `--structured-output` makes `response_format` JSON work; without it the request gets HTTP 400.
- **Checks:** tool calls 5/5, plus 3/3 and 2/2 on later starts (`test-tool-calls.ps1 -BaseUrl http://127.0.0.1:8412 -Model inkling-2-mini`); JSON mode parses; a red test image is named red; a code hidden in 7k-, 44k- and 122k-token prompts was found each time (the 122k prompt took 218 s).

Speed, `bench-depth.ps1` on GPU 1, thinking off, one round per engine, 3 measured runs per cell, not interleaved (an estimate). The engines did not run the same file: llama.cpp b12613 ran Unsloth's UD-Q4_K_XL (17.6 GB, q8_0 KV, 64K context, `-ub 256`), ninfer-all ran UD-IQ4_XS (F16 KV, 64K, DSpark on), so the ratio mixes engine and quantization. On the same UD-IQ4_XS file, ninfer-all's own 3090 measurements give 1.9x decode without DSpark ([its docs](https://github.com/iamwavecut/ninfer-all/blob/master/docs/inkling2.md#measurements)). Net tok/s, and prompt reads of the code prompt:

| | Code 2k / 51k | Essay 2k / 51k | Prompt read 2k / 51k |
|---|---|---|---|
| ninfer-all, UD-IQ4_XS | 113 / 72 | 94 / 64 | 1,982 / 1,029 |
| llama.cpp b12613, UD-Q4_K_XL | 43 / 37 | 44 / 37 | 730 / 379 |

Logs: `logs\inkling-bench-ninfer-all.console.txt`, `logs\inkling-bench-llama-b12613.console.txt`.

**Both GPUs (measured 2026-11-21).** ninfer-all cannot split Inkling into pipeline stages, and its `--tensor-attention positions` (splitting the cache by position) is for Qwen3.5-family models only, so the whole F16 KV cache stays on the first device. `--devices 1,0 --tensor-parallel` divides only the routed experts; `--tensor-split 1,3` puts three quarters of them on GPU 0 (the desktop card, x16) to leave GPU 1 room for the cache. The cards have no peer access, so their partial sums go through host memory every layer pass, which is what the decode loss is. Same method as the table above (`bench-depth.ps1`, thinking off, 3 runs per cell, one round, not interleaved: an estimate). Net tok/s:

| | GPU 1 / GPU 0 peak (desktop incl.) | Code 2k / 51k | Essay 2k / 51k |
|---|---|---|---|
| 1 GPU, UD-IQ4_XS, 128K | 22.9 GiB / - | 113 / 72 | 94 / 64 |
| 2 GPUs, UD-IQ4_XS, 384K, split 1,3 | 22.2 / 15.0 GiB | 95 / 65 | 74 / 48 |
| 2 GPUs, UD-IQ4_XS, 262K, split 1,1 | 21.0 / 11.8 GiB | 101 / 61 | 73 / 48 |
| 2 GPUs, UD-Q8_K_XL, 262K, split 1,3 | 20.4 / 18.9 GiB | 75 / 49 | 53 / 43 |

- **384K is near the ceiling:** the start log leaves 1.31 GiB of GPU 1 free. A code hidden in a 361,966-token prompt was found (`MAGENTA-7193-OTTER`, reasoning effort low); reading it took 1,760 s (206 tok/s on average, since attention cost grows with depth). The model is trained to 1M tokens (`n_ctx_train 1048576`), but 1M needs 32 GiB of F16 cache on one card.
- **UD-Q8_K_XL** (deleted 2026-12-21; 22.74 GiB, SHA-256 `86959198…`; the 2026-11-21 file in `models\inkling2-q8kxl\` was 22.06 GiB, `9272016b…`; from [WaveCut/Inkling-2-Mini-UD-Q8_K_XL-NInfer-v3](https://huggingface.co/WaveCut/Inkling-2-Mini-UD-Q8_K_XL-NInfer-v3)) is BF16 everywhere except the routed experts of layers 0-19, which stay NVFP4 as in the release, so it is the closest to the original weights. It does not fit one card with any useful context. The gain is small: Unsloth measures UD-IQ4_XS at a mean KL divergence of 0.0109 from it and the same top token 97.7% of the time, and ninfer-all's WikiText perplexity differs by 0.11%. On 2026-11-21.4 its 262K left ~3.7 GiB of GPU 1 free and GPU 0 at 18.9 GiB (512K since 2026-11-23.9, below).
- Checks: tool calls 3/3 on both two-GPU profiles; images and JSON mode were checked on the one-GPU profile only (same server flags).
- Logs: `logs\bench-depth-20261121-1818.txt` (split 1,1), `-1900.txt` (Q8), `-1909.txt` (384K), `logs\ink2gpu-*.log` (start logs of the trial runs).

**Why not the router yet.** llama.cpp added Inkling 2 on 2026-11-20 (ggml-org/llama.cpp#32694). Its loop fix (#32704, without which Unsloth measured perplexity ~130 instead of 7.65) merged on 2026-11-21, so b12613 is the first prebuilt that runs it correctly. It works (tool calls 3/3 on b12613), but:

- Inkling's attention has a per-position bias that llama.cpp's flash attention did not take on b12613 (#32740, merged 2026-11-23, in b12977 but not yet tried with Inkling), so it builds the whole attention matrix. On GPU 1 that is a 6.5 GiB compute buffer at 64K with `-ub 512`, which does not fit beside the 16 GiB model; `-ub 256` fits at 64K (21.1 GiB on the card). #32752, which shrank it further, was closed unmerged.
- Over both GPUs, `-sm layer` decoded 14 tok/s (2026-11-20), because the second and third passes of a looped layer keep their state on the other card (#32718, open). Tensor split for Inkling is #32751 (open).
- Experts on the CPU (`--n-cpu-moe`) give garbage output on looped layers (#32710, #32755). Full GPU offload, as here, is not affected.

The router moved to b12977 on 2026-12-09 (§ llama.cpp b12977 against b10951), so the build step is done; b12613 was deleted. The GGUF that was in `F:\AI\models\llm\unsloth\Inkling-2-Mini-GGUF` (`Inkling-2-Mini-UD-Q4_K_XL.gguf`, renamed from the repo's `Mainline_Support\*.gguf_file`, and `mmproj-F16.gguf`) was deleted on 2026-12-05. What is left: download the GGUF again, measure whether #32740 alone brings the compute buffer down enough to fit useful context on GPU 1, and only then add a preset and rerun its checks. Status on 2026-12-08: #32740 is in b12977 (release v1.1.1); #32752 was closed unmerged on 2026-11-24 in favor of #32883, itself closed unmerged, so #32740 is what is left to shrink the buffer (unmeasured); #32718 and #32751 are still open. The source build of #32704 and its source tree, superseded by b12613, were deleted on 2026-11-23.

**Other engines (checked 2026-11-21).**

- Strata: two open, unmerged PRs. Niko1221/Strata#6506 reports 120-124 tok/s decode on one 3090 and a Windows build. #6520 is a draft that loads the official NVFP4 checkpoint, at 92 tok/s on a 3090, and has no Windows build.
- ashalliants/ninfer-3090: Inkling serving merged on 2026-11-21 (#541), but it is not in a release yet (the latest is v0.18.0 from 2026-11-12), and its Inkling work targets Linux on the V100.
- ninfer-all's two-GPU expert split decoded 0.78-0.82x as fast as one card on two 3090s without peer access (its docs); measured here it is 0.84-0.90x on code (table above), worth it only for the longer context.
- Inkling 2 Small (594B total, 17B active) does not fit this PC: Unsloth's smallest GGUF, UD-IQ1_S, is 172 GB.

Not tested: video, more than one request at a time (`--max-concurrency`), streaming, and a long Pi session.

## DeepSeek-V4.1-Flash on Strata (measured 2026-12-29)

> **Removed 2026-12-29** (Paul's call): the size's config and run script, its 208 GiB of model files and pack, the
> `strata-dsv41` engine component and its catalog row are deleted. Kept as a record.

Was GSQ-RCO IQ1_S (96.7 GiB) with the IQ4_NL Engram, DSpark drafter and Q8_0 mmproj, engine `strata-dsv41` 0.1.94,
262K context, both GPUs.

**It does not fit.** Of about 106 GB of experts, 33 GB sit in VRAM. The RAM store takes up to 32 GB, but every slot is
as large as the largest expert (10.3 MB against an average of 6.8), so it holds only about 22 GB of them (estimate).
That leaves about 50 GB to the SSD and whatever Windows keeps in its file cache. Strata's planner predicts 3.5 GiB at
262K because it counts 58 of the 64 GB of RAM as free; about 48 GB were. Free RAM was 41 GB after the load and 4 GB
after the bench.

| Prompt | Net tok/s, code / essay | Prompt reading, tok/s |
|---|---|---|
| 2k | 17.1 / 19.8 | 110-145 |
| 52k | 15.2 / 15.9 | 440-470 |
| 128k | 12.4 / 14.3 | 490-510 |

`bench-depth.ps1 -Runs 3 -Warm 1`, server sampling, one run. The same prompt repeats within a depth, which warms the
expert cache (9.7 to 21 tok/s over four identical runs at 2k), so fresh work is likely slower. Not tried:
`--expert-profile <file>`, which saves routing counts for the next load; a `--model` launch has no profile by default,
so each load starts without one. Nor was the load checked for a VRAM spill: GPU 0 peaked at 24,040 MiB, and the tray's
check does not know the process `strata-dsv41`. Tool calls 3/3; images and answer quality not measured. Strata refuses `max` as this family's config `reasoning_effort` (none, low, medium,
high), so the config says `high`. Config keys added by hand: `before_load`, `reasoning_effort`, `open_browser`
false, and `--open` removed from the `run-*.bat`.

### Inkling 2 Mini on Strata (measured 2026-11-24)

> **Removed 2026-12-05:** both SQ-20 configs, their `run-*.bat`, the model files and the pack are deleted, and the tray and clients no longer list `inkling-2-mini-sq-20` (Paul's call). The Inkling engine component under `%LOCALAPPDATA%\Strata` stays. Kept as a record.
>
> **Superseded for speed (2026-11-24, later that day):** everything below was measured on Strata 0.2.20 / engine 0.1.66 on both GPUs. Strata 0.2.21 (engine 0.1.67) is installed and the config then ran on GPU 1 alone, where the DSpark drafter works (since that afternoon it runs the two-GPU split at 368,640, drafter off): one greedy 500-token code sample decoded 104-107 tok/s (369 drafted, 174 accepted) against 58 on the split (no drafts), 22.6 GiB used on GPU 1. A single sample, not a bench; the re-bench is [below](#re-bench-on-engine-0169-strata-0222-measured-2026-11-26) (S5).

Strata 0.2.20 added Inkling 2 Mini with its own engine (`strata-inkling`) and packs from [strata-engine/Inkling-2-Mini-Strata](https://huggingface.co/strata-engine/Inkling-2-Mini-Strata). SQ-20 (19.35 GB) matches the original model in every test on the card (KL 0.00000, same top token 100%). The Strata server only keeps 8 of Inkling's 48 layer passes as full-length cache (32 KiB a token at FP16) and can hold that cache in pinned host RAM; Strata's own planner (`strata_control\inkling_fit.compute`, run for this PC) puts 256K entirely in VRAM on both cards and 1M with 34.4 GB of cache in RAM.

**Result: ninfer stays the way to run Inkling.** On this PC Strata's Inkling decodes at about half of ninfer's speed, reads prompts at about 60% of it, and reaches 1M only by putting the whole cache in host RAM, which slows it further. Its edges are lossless weights and context past ninfer's 768K. Measured 2026-11-24 on Strata engine 0.1.66 (`strata-inkling` 0.1.66, SQ-20) against ninfer-all 2026-11-23.9 (`inkling2-mini`, UD-IQ4_XS, GPU 1, 256K), both cards undervolted ([AGENTS.md](AGENTS.md#the-machine)); work and logs in [dev-notes/archive/strata-inkling.md](./dev-notes/archive/strata-inkling.md#s2).

**Start it** from the tray (**Start Strata → Inkling 2 Mini SQ-20**) or `.\start-strata.ps1 -Model inkling-2-mini-sq-20`; model id `inkling-2-mini-sq-20`. The installed config runs both GPUs (layer split) at 368,640 tokens with the cache in VRAM.

`bench-depth.ps1`, thinking off, 3 measured runs per cell, 2 rounds interleaved (Strata, ninfer, Strata, ninfer), each engine at its default temperature 1.0. Net tok/s with decode in brackets, the two round medians:

| | Code 2k | Code 51k | Essay 2k | Essay 51k | Prompt read 2k / 51k |
|---|---|---|---|---|---|
| Strata, both GPUs | 50.0 / 50.2 (55.5 / 55.7) | 13.1 / 13.1 (48.0 / 48.1) | 46.8 / 47.0 (55.6 / 55.8) | 13.4 / 13.4 (48.0 / 48.0) | 1,301-1,305 / 1,146-1,148 |
| ninfer, GPU 1 | 114.4 / 115.8 (115.9 / 117.3) | 97.5 / 92.6 (101.7 / 98.7) | 102.6 / 103.9 (103.5 / 104.9) | 89.4 / 87.4 (92.3 / 91.6) | 2,020-2,021 / 2,190 |

- **The layer split is what costs Strata most.** Strata's own `strata-inkling --bench` (2,048-token prompt, 512 generated, no drafter): one GPU 78.6 tok/s, both GPUs 55.1 (with or without `--layer-split auto`; both run `cuda-ls`), prompt reads 1,332 against 1,375. Inkling's looped middle layers cross the split on every pass, as in llama.cpp #32718. On the split the DSpark drafter also reports no drafts (`draft_n` 0).
- **Strata on GPU 1 alone** (a config with `"gpu": 1` and no `--gpus`/`--layer-split`, one round, an estimate): code 84.4 / 50.7 net at 2k / 51k, essay 58.9 / 38.9, DSpark acceptance 0.23-0.43, prompt reads 1,385 / 1,212. At 1M its planner put 56K of cache in VRAM and 992K (31 GB) in host RAM at start, leaving 13.6 GB of RAM free. Faster than the split on code but still below ninfer; not installed.
- **A repeated prompt is re-read on the split.** Each 51k request took ~44 s of prompt reading again, so net speed falls to 13 tok/s; a conversation that only appends is reused (S1: Pi's second turn read 637 of 650 tokens from cache), and on one GPU a repeated prompt is reused as well. Strata ignores `ignore_eos`, so its essay replies stopped at 462 tokens at 2k (code ran the full 800); net speed at 2k includes that shorter reply.
- **1M with the cache in VRAM fails.** The config setup writes (both GPUs, `--max-context 1048576`) grows the cache in VRAM as it is used; on a 641k-token prompt it crashed the engine at 401,920 tokens (`VRAM exhausted growing elastic global KV cache`). With `--kv-offload on` the whole 1M cache goes to host RAM at start (32 GB; 13.1 GB of RAM left free) and the same prompt worked: a code hidden in 640,895 tokens was found in 3,536 s (181 tok/s on average, lowest free RAM 12.4 GiB), against 1,236 s for 699,323 tokens on ninfer's 768K profile. But decode at 2k drops to 38.4-39.4 tok/s. Hence the installed config of that day: 256K, no `--kv-offload` (368,640 on the split since 2026-11-24, see below) (the cache fit in VRAM up to ~386K in that run).
- **One thinking sample** (`reasoning_effort: high`, a longest-palindrome function checked against 6 cases; one run each, not a quality verdict): Strata (the `--kv-offload on` config) 67.0 s, 2,908 tokens, wrong (its even-length centres start at `i-1, i+1`); ninfer 19.6 s, 2,465 tokens, all 6 pass.
- Checks (S1): tool calls 3/3, a red picture named red, JSON mode parses, thinking `high` / `none` / default `low` as asked; a `reasoning_budget_tokens` budget is ignored, so only `max_tokens` caps a long think.
- Logs: `logs\ink-s2-{strata,ninfer}-r{1,2}.console.txt`, `logs\bench-depth-20261124-{0137,0152,0156,0211}.txt` (the rounds), `-0225.txt` (GPU 1), `-0344.txt` (`--kv-offload on`), `logs\ink-s2-enginebench.txt`, `logs\ink-s2-needle-strata.txt`, `logs\ink-s2-think-{strata,ninfer}.txt`, engine log `F:\AI\strata\terminal\strata-inkling-2-mini-sq-20.log`.

**Thinking.** Strata 0.2.20's server forces `reasoning_effort: "none"` and throws the model's thinking away (`terminal\serve\inkling_dialect.py`, upstream commit `5d84abe07`, issue Niko1221/Strata#6612). The model thinks anyway, so replies come back empty or wrong. Until 2026-11-24 `strata_overrides/inkling_thinking.py` patched that module in memory. **Strata 0.2.21's server fixes it** (`serve/inkling_dialect.py` passes a request's effort to the template, defaults to `low` (the installed configs set `"reasoning_effort": "high"` since 2026-11-30, see § opencode), honors `STRATA_INKLING_EFFORT`, and returns the thinking as `reasoning_content`; it also has default thinking budgets per level), so the override and its hook in `start-strata.ps1` were deleted (see git history for the code).

### ninfer-all 2026-11-23.9: MXFP8 KV cache (measured 2026-11-23)

Release `2026-11-23.9` stores the KV cache of Inkling's eight full-attention visits in MXFP8 by default, the format the release trained with: 16.5 KiB a token against F16's 32 KiB, a mean NLL change of +0.024% over 67,977 WikiText tokens ([ninfer-all's KV table](https://github.com/iamwavecut/ninfer-all/blob/master/docs/inkling2.md#kv-cache)). It also moved decode and verification attention onto tensor cores and added long-context prompt kernels. The `.ninfer` v3 files run unchanged. Each profile's context doubled in about the memory the old one used.

**One GPU, old build at 128K against new build at 256K**, `bench-depth.ps1` on GPU 1, thinking off, 3 measured runs per cell, 2 rounds per build interleaved (new, old, new, old). Net tok/s, the two round medians:

| | Code 2k | Code 51k | Essay 2k | Essay 51k | Prompt read 51k |
|---|---|---|---|---|---|
| 2026-11-23.9, 256K, MXFP8 | 114 / 114 | 94 / 95 | 102 / 103 | 89 / 89 | 2,183 / 2,200 |
| 2026-11-21.4, 128K, F16 | 105 / 111 | 75 / 78 | 95 / 95 | 65 / 64 | 1,043 / 1,039 |

Decode is 3-9% faster at 2k and 21-39% faster at 51k, and long prompts read 2.1x as fast. The one exception: the essay's 2k prompt read at 1,271-1,277 tok/s against 2,145-2,162 (the code prompt's 2k read did not drop). A code hidden in a 259,272-token prompt was found (`MAGENTA-7193-OTTER`, reasoning effort low) in 203 s, against 1,760 s for a 361,966-token prompt on the old build over both GPUs. GPU 1 peaked at 23,026 MiB, with no spill.

**Greedy, with and without DSpark** (one GPU, 256K, `bench-depth.ps1 -Temperature 0`, one round each, an estimate; both GPUs run their Afterburner undervolt, see [AGENTS.md](AGENTS.md#the-machine); the rows above use the release's default temperature 1.0, per the artifact's `README.md` § Sampling defaults). Net tok/s:

| | Code 2k / 51k | Essay 2k / 51k |
|---|---|---|
| `--spec none` | 105 / 94 | 105 / 95 |
| DSpark (default) | 137 / 102 | 106 / 92 |
| DSpark at temperature 1.0 (above) | 114 / 94-95 | 102-103 / 89 |

Without drafts, net speed is 105 tok/s at 2k and 94-95 at 51k. Greedy, DSpark adds 30% on code at 2k and 9% at 51k; on the essay it gains 1% at 2k (106 against 105) and loses 3% at 51k (92 against 95), within one round's noise. GPU 1 holds 22.0 GiB with `--spec none` (the drafter is not loaded) against 23.0 GiB.

**Long prompts over both GPUs** (768K profile, the needle test above, reasoning effort low): 370,730 tokens took 450 s and 699,323 tokens took 1,236 s, both answered correctly, with GPU 1 at 22,546 MiB and GPU 0 at 13.6 GiB at peak. Prompt reading slows with depth: about 410 tok/s near the end of the 699K prompt. On 2026-11-21.4, 361,966 tokens took 1,760 s. Those are first reads; a follow-up turn reuses the prefix: on a 98,913-token prompt the first question took 75 s and the follow-up 6.8 s, with 98,912 tokens from the cache (`cache_n`). Whether a 700K prefix (11 GiB of cache) survives another conversation in between is untested; it exceeds the default 8 GiB `--host-cache-mib`.

**Two GPUs**, one round each (an estimate), against the 2026-11-21 table above:

| | GPU 1 / GPU 0 (desktop incl.) | Start log free | Code 2k / 51k | Essay 2k / 51k |
|---|---|---|---|---|
| UD-IQ4_XS, 768K, split 1,7 | 22.5 / 13.5 GiB | 1.02 GiB | 100 / 80 | 79 / 65 |
| UD-Q8_K_XL, 512K, split 1,3 | 21.8 / 15.6 GiB | 1.77 GiB | 75 / 65 | 59 / 52 |

- 768K does not start with split 1,3: the workspace and CUDA graphs need 71 MiB more than GPU 1 has left. Split 1,7 keeps 16 of the 128 routed experts on GPU 1 and 112 on GPU 0.
- 1M (the model's trained length) starts only with `--kv-dtype rk8v4` (12.75 KiB a token) and split 1,7, leaving 282 MiB free: too tight under WDDM, so not installed.
- RAM is not a way to more context for Inkling: ninfer-all keeps the whole cache on the first device (`--kv-resident` is Flash-Next only), and experts in host memory (`--expert-residency host`) roughly halve decode.
- Checks through `start-ninfer.ps1` for all three profiles: tool calls 3/3, `response_format` JSON parses, and a solid red image is named red (GPU 1 at 23,040 MiB with the image on the one-GPU profile).
- Logs: `logs\ink-bench-{new,old}-1gpu-r{1,2}.console.txt`, `logs\ink-bench-new-2gpu-768k.console.txt`, `logs\ink-bench-new-q8-512k.console.txt`, `logs\ink-check-profiles-20261123.txt`, `logs\ink-check-images-20261123.txt`, `logs\ink-needle-256k-vram.txt`, `logs\ink-bench-greedy-{nospec,dspark}.console.txt`, `logs\ink-extra.console.txt` (370K and 699K prompts), start logs `logs\ink-arm-*.log`.

#### Re-bench on engine 0.1.69 (Strata 0.2.22, measured 2026-11-26)

`bench-depth.ps1 -BaseUrl http://127.0.0.1:8411 -Depth 2000,51000 -Runs 3`, thinking off, default temperature 1.0, 3 measured runs per cell, 2 rounds interleaved (split, GPU 1, split, GPU 1), both cards undervolted ([AGENTS.md](AGENTS.md#the-machine)), nothing else on the GPUs (ComfyUI closed). Net tok/s (decode in brackets), the two rounds:

| | Code 2k | Code 51k | Essay 2k | Essay 51k | Prompt read 2k / 51k |
|---|---|---|---|---|---|
| **Split**, 368,640, no drafts | 56.5 / 56.4 (56.8 / 56.6) | 48.2 / 48.3 (48.4 / 48.5) | 56.4 / 56.4 (56.8 / 56.9) | 48.2 / 48.3 (48.4 / 48.5) | 1,390-1,890 / 1,530-1,560 |
| **GPU 1 alone**, 262,144, DSpark | 84.9 / 85.1 (85.7 / 85.7) | 59.4 / 59.8 (59.8 / 60.2) | 66.4 / 66.5 (67.0 / 67.0) | 53.4 / 53.5 (53.9 / 53.9) | 2,050-2,060 / 1,670-1,690 |

- **The split decodes the same as on 0.1.67 (55.7 / 48.1 decode) and no longer re-reads a repeated prompt**: a 51k request's net speed was 13 tok/s on 2026-11-24 and now equals its decode (48 tok/s), and the 51k read is 1,530-1,560 tok/s against 1,146. The drafter drafts nothing here (`draft_n` 0). Strata now stops essays only at `max_tokens` (1,000 tokens), so the essay column no longer includes a short reply.
- **GPU 1 alone is 50% faster on code at 2k, 23-24% at 51k and 18% / 11% on the essay**, with DSpark acceptance 0.40-0.42 on code and 0.21-0.24 on the essay (one GPU 2026-11-24 estimate: 84 / 51 net on code; the 51k cell is up 17%). Prompt reads are faster too (about 2,060 against 1,390-1,890 at 2k, 1,680 against 1,540 at 51k). Against ninfer on GPU 1 (115 / 95 net on code, the 2026-11-24 medians) it is 25% slower at 2k and 37% at 51k.
- **Why the split stays installed.** At 256K GPU 1 alone puts 56,320 tokens of global KV in VRAM and maps 205,824 in host RAM (start log, 22.7-23.0 GiB used; the 51k prompt fits inside the VRAM window, so this bench does not show the cliff). The 2026-11-24 measure on that layout: 2.7 tok/s at a 108k-token request. The split keeps up to 368,640 in VRAM (above). The GPU 1 config was built from the installed one by dropping `--gpus 2 --layer-split auto`, setting `"gpu": 1` and `--max-context 262144`; it stays beside it as `strata-inkling-2-mini-sq-20-gpu1.json` and `run-inkling-2-mini-sq-20-gpu1.bat` (`.\start-strata.ps1 -Model inkling-2-mini-sq-20-gpu1`; not in the tray). Use it only for short agent turns.
- Not measured: more parallel slots (no client here sends parallel requests); thinking length and quality (A3 of [context-and-quality-benches.md](./dev-notes/archive/context-and-quality-benches.md)); the split above 368,640.
- Logs: `logs\ink-s5-{split,gpu1}-r{1,2}.console.txt`, `logs\bench-depth-20261126-*.txt` (summaries) and `.jsonl` (every run).

#### Context ceiling on the split (measured 2026-11-24)

Why: on GPU 1 alone at 256K the start log auto-offloads (`global KV = 56320 VRAM + 205824 mapped host tokens`), and a
108k-token agent request decoded at 2.7 tok/s (48 tok/s at 57k, 7.8 at 72k, 3 at 100k; `/metrics` showed ~10 GB/s of
PCIe receive and GPU 1 at 100%). Fix: `--gpus 2 --layer-split auto`, no drafter benefit (it does nothing on the split).
Engine 0.1.67, fp16 KV, both cards undervolted, one needle prompt per size (`MAGENTA-7193-OTTER` mid-prompt, effort
low, `max_tokens` 300, filler of numbered log lines at ~19.8 tokens each):

| `--max-context` | Prompt tokens | Found | Time | Peak GPU 0 / GPU 1 |
|---|---|---|---|---|
| 327,680 | 299,538 | yes | 484 s | 15.8 / 19.1 GiB |
| 368,640 | 330,384 | yes | 576 s | 16.2 / 20.0 GiB |
| 368,640 | 355,260 (96%) | yes | 637 s | 16.4 / 20.7 GiB |

Cache cost ~29 KB a token on GPU 1; no offload line and no LOW in the start log, no spill. 368,640 is installed. 0.2.20
died at 401,920 tokens on a split with the drafter loaded, so the ceiling above 368,640 is untried. Decode speed on the
split at depth is not measured yet (S5).

### The `rk8v4` cache on ninfer-all: more context in the same memory (measured 2026-12-06)

ninfer-all's `--kv-dtype rk8v4` (8-bit keys, 4-bit values) stores Inkling's cache at 12.75 KiB a token against MXFP8's 16.5 KiB; its own table measures WikiText mean NLL +0.013% for `rk8v4` and +0.024% for MXFP8 ([docs/inkling2.md](https://github.com/iamwavecut/ninfer-all/blob/master/docs/inkling2.md)). MXFP8 is the default because the release was trained with it. Both profiles were started by hand on build `2026-12-06.2` with their `start-ninfer.ps1` flags plus `--kv-dtype rk8v4` and a larger `--max-context` (no prefix cache file), driver 621.47, both GPUs undervolted:

| Profile | Context with MXFP8 (today) | Largest with `rk8v4` | Free at start | Needle (37% in) | GPU 1 peak | Tool calls |
|---|---|---|---|---|---|---|
| `inkling2-mini-swift`, GPU 1 | 262,144, `free 650 MiB` | **360,448** (352K, +38%) | 566 MiB | found at 346,894 tokens, 258 s | 23,010 MiB | 3/3 |
| `inkling2-mini-q8`, both GPUs, split 1,3 | 524,288, `free 1.85 GiB` | **688,128** (672K, +31%) | 1.10 GiB | found at 666,849 tokens, 989 s | 22,472 MiB | 3/3 |

- **Sizes tried.** One card: 393,216 fails to start (the workspace needs more than the 726 MiB left), 376,832 starts with 310 MiB free, 360,448 with 566 MiB, 344,064 with 838 MiB, 327,680 with 530 MiB (smaller contexts do not always leave more free). Two cards: 720,896 starts with 586 MiB free, 704,512 with 874 MiB, 688,128 with 1.10 GiB, 655,360 with 1.62 GiB, 622,592 with 2.15 GiB. The plan's floors were 500 MiB on one card and 1.0 GiB on two.
- **Speed is unchanged**, one round each (`bench-depth.ps1 -Depth 2000,52000 -Runs 3`, net tok/s, code / essay at 2k and 51k): Swift 135.6 / 116.0 and 107.0 / 94.5 against MXFP8's 136.9 / 108.6 and 108.8 / 92.9 (the three-round medians of the same day's build check, § ninfer-all 2026-12-06.2); Q8 76.4 / 67.3 and 59.6 / 53.3 against 75.9 / 66.8 and 57.1 / 53.7.
- **Not measured:** answer quality beyond the needle and the tool calls. The cost is a cache format the model was not trained with.
- **Adopted for both profiles 2026-12-06 (Paul's call):** `--kv-dtype rk8v4` in each row's `args` of `ninfer-profiles.json`, contexts 360,448 and 688,128, listed so in Pi, VS Code chat and opencode (Hermes has no ninfer provider). To go back, drop the flag and restore 262,144 / 524,288, the `detail` labels (256K / 512K) and the client contexts (Pi `contextWindow`, VS Code `maxInputTokens` = context − 32,768, then `sync-opencode.ps1`). The old MXFP8 `.pfx` cache files do not restore under the new format.

### Inkling's context cache: host budget and cache file (2026-11-23)

Inkling keeps one sequence; when a request ends its state is copied to a pinned host-RAM image, and the next request resumes from it (`cache N (100%, turn closure)` in the log). The default host budget is 8 GiB, and a 379k-token image is ~6 GiB. In one 768K session (opencode, thinking high) requests #86, #88 and #143 each re-read their whole prompt (3 min at 195k, 7 min 50 s at 379k) with `cache 0`, while the prompts had only grown by 1-3k tokens; `/metrics` then showed `ninfer:context_occupancy{pool="host_kv_bytes"}` at 7.76 GiB of 8. That the full budget caused the misses is likely, not proven.

- `start-ninfer.ps1` now passes `--host-cache-mib 20480` (up to 20 GiB of pinned RAM, taken as images are stored) and `--prefix-cache-file F:\AI\ninfer-3090\cache\<profile>.pfx`, which saves the host cache at a clean stop and restores it at the next start of the same profile and build.
- The save happens only on a graceful stop, so `stop-ninfer.ps1` sends `POST /shutdown` (the server's `--admin-token`, kept in `logs\ninfer-admin-token`) and waits up to 300 s before it falls back to a kill. A killed server, or one started without the token, writes no file.
- Checked 2026-11-23 with a 10,280-token prompt: first request `cache 0`, stop in 3.6 s with `prefix cache saved: 4 images, 1666.9 MiB`, restart restoring them in 1.1 s, the same prompt then `cache 10,279 (100.0%)`. Not yet seen with a 379k conversation.
- **Image size** (same day, 20 GiB budget, four distinct 142,947-token prompts, interleaved with nothing else): one conversation took 5.05 GiB of `host_kv_bytes` after its first request and 9 GiB more after the second (it keeps the earlier turn's image too), and the total stopped at 18.0 GiB once the budget was full, without errors, so 18 GiB of pinned RAM was fine on this PC. That is ~36 KiB per prompt token, so a 379k conversation is ~13 GiB. **`--host-cache-mib 24576` does not start**: `failed to pin 24576 MiB of host memory (cudaHostRegister failed: out of memory)` with 42.8 GB of RAM free, so 20480 is the largest tried that works (between 20 and 24 GiB untried). A stop with 18.4 GiB of images wrote a 19.3 GB file in 13 s (the whole stop took 17 s); a restart restored a file cut to 10 GB (3 whole images, 5 s), so a partial file is tolerated.

### ninfer-all 2026-11-25.3 (measured 2026-11-25)

The release notes carry no changelog (a download table and "CI does not run inference"), so what changed since `2026-11-23.9` comes from the 79 commits between `5fdefb3` and `5fe3107` and the repository's [README](https://github.com/iamwavecut/ninfer-all#whats-new) and [docs/inkling2.md](https://github.com/iamwavecut/ninfer-all/blob/2026-11-25.3/docs/inkling2.md). For Inkling on this PC:

- **New 2026-11-24 artifacts.** Unsloth re-uploaded its GGUFs on 2026-11-23 with a new DSpark drafter layout (`dspark-Inkling-2-Mini-Q8_0.gguf`); an artifact converted from the earlier layout is refused by current engines (`--spec none` runs it without the drafter). WaveCut re-published all six artifacts on 2026-11-24 with the mainline drafter and incoai's DFlash2 drafter (`--spec dflash2`) inside. The installed UD-IQ4_XS is now 17,230,821,888 bytes (16.05 GiB; SHA-256 `2edfaa11…`) in `models\inkling2-iq4xs-20261124\`, UD-Q8_K_XL 24,421,141,504 bytes (SHA-256 `86959198…`) in `models\inkling2-q8kxl-20261124\`. **The Q8 repository's newest revision stores layers 20-23's experts as MXFP8 and needs a release after `2026-11-25.3` (older builds stop at `unknown tensor format: mxfp8`); the installed file is revision `8063174c` with BF16 banks.** Re-download only after a newer release.
- **Speed.** Decode and verification kernels are faster (far-field attention at two groups of 32 rows, dependent launches, a read-ahead of the next visit's experts), DSpark's Markov head scores 16,384 candidates per draft row, and the host expert tier is cheaper to use. The upstream figures are RTX 3090 and RTX 5090 numbers, not this PC's.
- **WDDM.** CUDA graphs are decided before the memory checks and the 64 MiB launch reserve is charged only where they are on (a 3070 Ti under Windows 11 field report); explicit KV capacities leave 64 MiB free. Every profile still starts with the same context: `free 538 MiB` (256K, one GPU), `1.02 GiB` (768K), `1.77 GiB` (512K Q8) in the start logs.
- **Options, none enabled.** `--spec dflash2` (faster than DSpark on short greedy answers, slower at temperature 1.0 and on long documents per upstream; the default stays DSpark), `--loop-kv last-full` (halves the KV that grows with context, so more than 768K could fit, but lossy: the output changes) and `--no-structured-output-instruction`.
- **Other.** `/shutdown` and `--prefix-cache-file` work as before. The old `.pfx` files do not restore (`holds no image of this build, model and configuration`); the file is named by profile only, so each is overwritten at the next graceful stop and a rollback starts with a cold cache. The 2026-11-23.9 build and the 2026-11-21 artifacts stay on disk for rollback (`$InklingBuild`, `$IQ4XS`, `$Q8KXL` in `start-ninfer.ps1`).

All three profiles start through `start-ninfer.ps1` and pass `test-tool-calls.ps1` 3/3. `bench-depth.ps1`, thinking off, 3 measured runs, one round, default temperature (an estimate; the 2026-11-23.9 column is the table above, other file, other day), net tok/s:

| | GPU 1 / GPU 0 (desktop incl.) | Code 2k / 51k | Essay 2k / 51k |
|---|---|---|---|
| UD-IQ4_XS, 256K, 2026-11-25.3 | 23,040 / - MiB | 119 / 94 | 105 / 89 |
| UD-IQ4_XS, 256K, 2026-11-23.9 | 23.0 GiB / - (as measured then) | 114 / 94-95 | 102-103 / 89 |
| UD-Q8_K_XL, 512K, 2026-11-25.3 (2k only) | 21,790 / 17,242 MiB | 80 / - | 59 / - |
| UD-Q8_K_XL, 512K, 2026-11-23.9 | 21.8 / 15.6 GiB (as measured then) | 75 / 65 | 59 / 52 |

So no clear speed change on this PC: the one-GPU profile is +4% on code at 2k and equal elsewhere, and the Q8 profile is +7% on code at 2k (75 to 80), all inside one round's noise; Q8's essay is equal (59) and its 51k cells were not run. The reason to update is the artifact and drafter layout, DFlash2 as an option, and staying on a build upstream still fixes. The 768K profile was started and tool-checked, not benched. Logs: `logs\bench-depth-20261125-1644.txt` (one GPU), `-1651.txt` (Q8), `logs\ink-new-start.out`.

### ninfer-all 2026-12-01.4 (measured 2026-12-01)

`inkling2-mini` starts on it with `free 560.0 MiB` (538 on 2026-11-25.3) and passes `test-tool-calls.ps1` 3/3. `bench-depth.ps1 -Depth 2000,52000 -Runs 3`, one round, net tok/s: code 124.8 / 98.5, essay 105.1 / 91.0 at 2k / 51k, against 119 / 94 and 105 / 89 on 2026-11-25.3 (+4-5% on code, an estimate; `logs\bench-depth-20261201-1400.txt`). The old `.pfx` cache did not restore, as expected. The two-GPU profiles were not started. The release notes again carry no changelog; this comes from the 340 commits between `5fe3107` and `7c55530`, the repository's What's New and [docs/inkling2.md](https://github.com/iamwavecut/ninfer-all/blob/7c5553000779eec3f0a3f79f3cb7c6a1b9b98453/docs/inkling2.md). Upstream figures, not this PC's. For Inkling on this PC:

- **Tool calls:** a call the model closed without its trailing JSON delimiters is now repaired instead of failing (`22ace19`, `4d24e93`).
- **Prompt reads:** Inkling prefill is faster (shared prompt passes, the MoE row sums formed once per chunk, FP32 products in k-split tiles instead of cuBLAS, cheaper controller products); upstream measured 1.7% on an A40 for one of these.
- **UD-Q8_K_XL with MXFP8 banks now loads.** The Q8 repository's newest revision stores layers 20-23's experts as MXFP8: 19.1 GiB against the installed 22.7 GiB with BF16 banks, the same products bit for bit, and slightly faster (81.7 against 79.7 tok/s on an RTX 3090). It would free ~3.6 GiB across the two cards for the `inkling2-mini-q8` profile; not downloaded.
- **New options, none enabled:** `--loop-cd-omega` (LoopCD-Hidden, a reasoning steer the release did not train with; changes the output), `--loop-kv last-full` (halves the context cache for +0.85% NLL, so GPU 1 alone could hold far more than 256K), a KV host tier, and up to 64 requests at once.
- **WDDM and pinning:** a refused pin now leaves room for later pins; host and disk experts decode without CUDA graphs under WDDM unless `--cuda-graph` (no profile here uses host experts).
- **Rollback:** `2026-11-25.3` stayed in `F:\AI\ninfer-3090` until 2026-12-05 (deleted then). Expect the `.pfx` cache files not to restore across builds, as on the last update.

**Other Inkling engines (checked 2026-11-23), none adopted:**

- **Unsloth's "1.9x faster" (2026-11-23)** applies only to Unsloth's own desktop runtime: the updated GGUFs load in llama.cpp without the speedup. Its 125 tok/s is on an RTX Pro 6000; ninfer-all's own measurement of 1.9x over llama.cpp on a 3090 is the same gain, already in use here.
- **[alesha-pro/maya-inkling-mini](https://github.com/alesha-pro/maya-inkling-mini)**, an engine from the Strata line (Project Maya): one 3090 on Linux, 124 tok/s at 4K, 90.6 at 128K, 344K context with an FP8 cache, its own DSpark drafter. That is level with ninfer-all 2026-11-23.9. It loads only UD-Q4_K_XL, its Windows build is a community port to compile from source with no published numbers, and its two-GPU mode was tested on a 5080 with a 4060 Ti.
- **[peaster/inkling-2-mini-vllm-2x3090](https://github.com/peaster/inkling-2-mini-vllm-2x3090)**, a patched vLLM image: tensor parallel over two NVLinked 3090s, 196K context, 143 tok/s decode (223 on code with DSpark) and about 7,000 tok/s prompt reads. It is Docker on Linux only, untested without NVLink, and every layer would cross GPU 1's PCIe x4 link here. Worth a trial only on the [Ubuntu dual boot](plans/ubuntu-dual-boot.md), if prompt reads become the bottleneck.

### Swift Inkling 2 Mini (measured 2026-12-03)

**Sampling changed 2026-12-20:** the profile now passes its card's `top_p` 0.95, `top_k` 20 and `min_p` 0. Every figure in this section and in the later ninfer-all sections was measured before that, with ninfer's defaults (temperature 1.0, `top_k` 64).

[ukisai/Swift-Inkling-2-Mini](https://huggingface.co/ukisai/Swift-Inkling-2-Mini) is Inkling 2 Mini retrained to think less. It runs beside the base model as `inkling2-mini-swift`: IQ4_XS, GPU 1 alone, 256K context at the time (352K with the `rk8v4` cache since 2026-12-06), images, thinking at `max` by default (the effort it was trained for). Everything here ran on ninfer-all `2026-12-03.1`, driver 621.47, GPU 1 undervolted to 1650 MHz.

**Against the base model**, one round each, base first (not interleaved, so an estimate): the 50-task set of `bench-thinking.ps1` (20 HumanEval, 30 MATH, 32,768-token cap).

| | Solved | Thinking tokens, mean / median | Whole set |
|---|---|---|---|
| Base, `high` (its default) | 49/50 | 2,862 / 926 | 1,141 s |
| Base, `max` | 50/50 | 2,898 / 867 | 1,144 s |
| Swift, `high` | 50/50 | 1,281 / 495 | 491 s |
| **Swift, `max` (its default)** | 49/50 | 1,882 / 577 | 700 s |

Swift at its default thinks 34% less than the base at its default and finishes the set 39% sooner. Both misses are the same task (HumanEval/32); the set is too easy to rank the two on quality. On harder questions the publisher reports GPQA Diamond 85.45% at `max` and 84.44% at `high`, against 86.67% and 86.46% for the base. Pick `high` in the client for the shortest thinking.

`bench-depth.ps1`, thinking off, 2 runs per model, not interleaved (an estimate), net tok/s at 2k / 51k:

| | Code | Essay | GPU 1 peak |
|---|---|---|---|
| Base | 124 / 103 | 108 / 93 | 23,018 MiB |
| Swift | 140 / 117 | 107 / 94 | 22,926 MiB |

Swift passes `test-tool-calls.ps1` 3/3, reads images, and found a code hidden in a 256,761-token prompt (152.8 s, GPU 1 peak 22,932 MiB, no spill). Logs: `logs\bench-thinking-20261203-{0202,0221,0243,0252}.txt`, `logs\bench-depth-20261203-{0200,0241}.txt`.

**Answer quality against Swift 1.5 (measured 2026-12-06).** Three rounds of the same 50-task set at `xhigh` (the effort of Swift 1.5's bar), ninfer-all `2026-12-06.2`, the `inkling2-mini-swift` profile (GPU 1, 256K), a fresh start and one short warm-up reply before each round. Driver 621.47, GPU 1 undervolted to 1650 MHz. Swift 1.5's row is [its 2026-11-13 run](#swift-15-iq3_s-against-unsloth-31-ud-iq3_xxs-measured-2026-11-13) on Strata, both GPUs:

| | Solved, math / code | Wall s per task, median | Wall s per 50-task round, median (range) | Thinking tokens, median / mean |
|---|---|---|---|---|
| Swift Inkling 2 Mini, `xhigh` | 89/90, 58/60 | 4.5 | 686 (587-816) | 502 / 1,909 |
| Swift 1.5 IQ3_S, `xhigh` | 90/90, 60/60 | 6.5 | 948 (815-1,062) | 347 / - |

- **The set barely separates them.** Swift Inkling missed 3 of 150: HumanEval/32 twice (`NameError: name 'poly' is not defined`: the answer drops the `poly` helper the prompt defines; the base model and Swift Inkling also missed this task on 2026-12-03) and one math task (`intermediate_algebra/2022`) that used all 32,768 tokens thinking in round 2 (it solved it in the other two rounds, with 19,305 and 10,144 thinking tokens). Swift 1.5 solved all 150. Three misses in 150 is too few to rank them on quality; the publishers' scores on harder tests are in the model finder.
- **Swift Inkling finishes a round 28% sooner** (686 against 948 s) and a median task 31% sooner, though it thinks a median 45% more tokens per task: on one card it decodes faster than Swift 1.5 does on two.
- The effort reaches the model: on two math tasks the median thinking was 182 tokens at `low` and 292 at `xhigh`. `xhigh` thinks about as much as `max` did on 2026-12-03 (mean 1,909 against 1,882).
- Logs: `logs\bench-thinking-20261206-{0319,0329,0344}.txt` (effort check: `-0318.txt`).

**The artifact** was converted here on the CPU in 21 s: `F:\AI\ninfer-3090\models\swift-inkling2-iq4xs\`, 16,578,757,632 bytes. Swift's config, tokenizer, chat template and drafter weights are byte-identical to the base model's, so the base model's drafters and vision tower go in. From a clone of ninfer-all at `1df7897c45a6`, in a venv with CPU torch and `gguf`:

```powershell
python -m tools.convert --model <hf> --recipe inkling2_gguf `
  --source gguf=Swift-Inkling-2-Mini-IQ4_XS.gguf --source vision=mmproj-Inkling-2-Mini-Q8_0.gguf `
  --source dspark=dspark-Inkling-2-Mini-Q8_0.gguf --source dflash2=<dflash2> `
  --components text,vision,dspark,dflash2 --name Swift-Inkling-2-Mini-IQ4_XS `
  --out Swift-Inkling-2-Mini-IQ4_XS-ninfer-v3.ninfer --device cpu
```

`<hf>` holds the model repo's `config.json`, `generation_config.json`, tokenizer files and `chat_template.jinja`; the GGUF is from `ukisai/Swift-Inkling-2-Mini-GGUF`. Gabt123's two ready-made Swift `.ninfer` files (24.2 GB and 18.9 GiB) should not fit 262K on one card (estimate).

**ninfer-all `2026-12-03.1`** is 19 commits after `2026-12-01.4`. For Inkling they add LoopCD-Logits (off by default) and a decode change; the base model's speed is unchanged (124 / 103 code against 124.8 / 98.5). The base profile's tool calls and the two-GPU profiles have not been run on it yet. `2026-12-01.4` stayed on disk for rollback until 2026-12-05.

### ninfer-all 2026-12-14.6 (measured 2026-12-14)

Installed in place of `2026-12-07.7`: 259 commits (`e8dda60` to `ceb26c3`), the CUDA 12.9 package (now also built for
Pascal, `sm60-61`), archive SHA-256 matched, and the same `configs\qwen3.8-27b-dflash2.ini`. The release's What's New
lists, for 2026-12-08 to 12-14: concurrent prefill on by default for Qwen3.5-core models (Qwen3.8-27B) and a cap on
prefill spans while a short request joins, a shared KV page pool for Inkling 2 (`--kv-page-budget`, off by default),
shared active KV pages, a Vision embedding cache for Qwen4 and Flash-Next (`--vision-embedding-cache`, off), Qwen4
DMTP drafting, Ada FP8 prefill, faster weight loading, and RTX 3090 route keys in the device profile. Most of the rest
is Qwen4, DeepSeek-V4.1, Pascal and Blackwell work. For one conversation at a time none of the new options applies, so
the profiles are unchanged; the page pool and concurrent prefill only matter with several requests at once.

Each profile was started once on the old build and once on the new (`start-ninfer.ps1 -Build <folder>`), each a fresh
start. One `bench-depth.ps1 -Depth 2000,52000 -Runs 3` round per build, thinking off, net tok/s, both GPUs undervolted
as usual (`logs\bench-depth-20261214-{1322,1329,1337}.txt` old, `-{1325,1333,1343}.txt` new):

| Profile | Start log free | Tool calls (new) | Code 2k / 52k, old → new | Essay 2k / 52k, old → new |
|---|---|---|---|---|
| `qwen38-27b` | 622 MiB, both | 3/3 | 192.3 / 166.3 → 200.6 / 170.6 | 101.9 / 88.0 → 97.7 / 87.4 |
| `inkling2-mini-swift` | 566 MiB, both | 3/3 | 137.5 / 120.5 → 152.5 / 118.8 | 105.2 / 92.7 → 109.2 / 95.6 |
| `inkling2-mini-q8` | 1.10 GiB, both | 3/3 | 77.6 / 64.6 → 74.8 / 66.6 | 60.6 / 55.0 → 59.8 / 54.1 |

**The builds are level** within one round's spread (the 2k code cells swing with drafter acceptance). Contexts and
VRAM did not change (peak GPU 1: 22,934 / 23,010 / 22,472 MiB). The `.pfx` context caches did not restore on the
new build, as after every update, and no stop logged `FATAL`. The old build and its archive were deleted.

### ninfer-all 2026-12-07.7 (measured 2026-12-07)

96 commits after `2026-12-06.2`. For the profiles here they bring shared host pages between context images (now the default), a fix for a speculative round's request finishing early, Qwen4-35B-A3B support (not used: Qwen4 runs on Strata) and Windows pinning fixes; the package has the same files and the same `configs\qwen3.8-27b-dflash2.ini`. Driver 621.47, both GPUs undervolted, each profile started with `start-ninfer.ps1`, one `bench-depth.ps1 -Depth 2000,52000 -Runs 3` round (net tok/s, thinking off; estimates against the earlier medians):

| Profile | Ready | Tool calls | Code 2k / 52k | Essay 2k / 52k | Before (2026-12-06.2) |
|---|---|---|---|---|---|
| `inkling2-mini-swift` (GPU 1, 23,010 MiB peak) | ~12 s | 3/3 | 136.4 / 110.9 | 105.4 / 95.1 | code 136.9 / 108.6, essay 108.8 / 92.9 (MXFP8) |
| `inkling2-mini-q8` (both, 15,337 / 22,432 MiB) | ~15 s | 3/3 | not run | not run | |
| `qwen38-27b` (GPU 1, 22,936 MiB peak) | ~12 s | 3/3 | 195.5 / 177.5 | 96.8 / 93.3 | code 192 / 167, essay 93 / 83 (without the profile's loop guard) |

- **The context cache files did not carry over:** each profile logged `prefix cache not restored` (the file holds no image of this build) and starts empty once. Expect it after every ninfer upgrade.
- On the Qwen stop, the log shows `FATAL engine unavailable after an engine-wide failure` 15 ms into the cache save; the save still finished (5,141 MiB in 1.5 s) and the process exited. Not on the Inkling Q8 stop (the Swift stop's log was already rotated away). Watch for it.

### ninfer-all 2026-12-06.2 (measured 2026-12-06)

Installed 2026-12-06 in place of `2026-12-03.1` (88 commits, `1df7897` to `bd95713`; CUDA 12.9 package, archive SHA-256 matched). What's New lists nothing for Inkling since 2026-12-01: the new models are Qwen4, Hy4-Flash and looped DeepSeek and Qwen4. What touches Inkling on Windows, from the commits: EcoQoS turned off and overlapped artifact reads (`18f8341`), a warning when WDDM spills VRAM, `reasoning_effort=off` accepted and stops and penalties kept out of tool-call arguments (`573e529`), each request in a shared prompt pass sampling its own first token (`b191ebd`), faster DFlash2 drafter layers and MoE routing, and prompt media bounded by the context instead of 32,768 merged tokens. Both profiles start with the same context as before; the old `.pfx` cache files did not restore, as on every update.

Driver 621.47, both GPUs undervolted (1680 / 1650 MHz at 850 mV). `bench-depth.ps1 -Depth 2000,52000 -Runs 3`, thinking off, default temperature, net tok/s. **Swift, old build against new**, three rounds each, interleaved (old, new, old, ...), each after a fresh start; medians of the round medians, with the range:

| `inkling2-mini-swift` | Start log free | Code 2k | Code 51k | Essay 2k | Essay 51k |
|---|---|---|---|---|---|
| `2026-12-03.1` | 650 MiB | 131.7 (129.3-138.0) | 110.4 (108.5-111.4) | 107.8 (107.4-108.5) | 92.8 (92.4-93.7) |
| `2026-12-06.2` | 650 MiB | 136.9 (131.3-154.7) | 108.6 (108.4-110.3) | 108.8 (108.6-109.4) | 92.9 (92.6-93.1) |

So the builds are level; the 2k code cell swings with the drafter's acceptance (0.53-0.60). GPU 1 peaked at 22,926 MiB on both. The 140 / 117 of 2026-12-03 was two runs, one round, and is not reproduced by either build here. Swift passes tool calls 3/3 on the new build. Logs: old build `logs\bench-depth-20261206-{0251,0258,0304}.txt`, new build `-{0254,0301,0308}.txt`; `-0236.txt` is a first check of the new build before the A/B (code 134.0 / 109.8), not counted.

**Q8 on the new build** (the first start of this profile since `2026-11-25.3`), one round: tool calls 3/3, start log `free 1.85 GiB` (1.77 on `2026-11-25.3`), GPU 1 / GPU 0 peak 21,712 / 15,723 MiB with the desktop, code 75.9 / 66.8 and essay 57.1 / 53.7 at 2k / 51k (`2026-11-25.3`: 80 and 59 at 2k; `2026-11-23.9`: 75 / 65 and 59 / 52). Log: `logs\bench-depth-20261206-0312.txt`.

### Inkling 2 Mini, text only on GPU 1 (measured 2026-11-30)

> **Removed 2026-12-05:** the profile below is gone (Paul's call: `inkling2-mini` reads images on the same file, and 32K more context was not worth a lane). Kept as a record of the ceiling.

**Why:** on GPU 1 alone the context is bounded by VRAM, not by the model (it was trained to 1M). Dropping `--vision` frees the vision tower (56 MiB) and its picture workspace (580 MiB). The `inkling2-mini-text` profile is the same UD-IQ4_XS file and build (`2026-11-25.3`) without `--vision`, at `--max-context 294912` (288K).

**Ceiling.** Start log, GPU 1 alone, desktop on GPU 0:

| `--max-context` | Images | Start | Prompt chunk | `free` after the caches |
|---|---|---|---|---|
| 262,144 | yes (installed profile) | yes | 1,024 tokens | 538 MiB |
| 262,144 | no | yes | 2,048 tokens | 316 MiB |
| 294,912 | no (adopted) | yes | 512 tokens | 592 MiB |
| 311,296 | no | no: 19 MiB short | - | - |
| 327,680 | no | no | - | - |

The MXFP8 cache costs about 22 KiB per token on this build (5,690 MiB at 262,144 tokens, 6,340 MiB at 294,912). The engine spends spare memory on bigger prompt chunks first, so the extra 32K costs prompt-read speed.

**Checks, through `start-ninfer.ps1 -Model inkling2-mini-text`:** tool calls 3/3; a code hidden at half depth in a 286,489-token prompt was found (231 s); GPU 1 peaked at 22,984 MiB (22.4 GiB) during it; `/v1/models` reports `"vision": false`.

**Cost.** The same 253,769-token needle prompt, once on each profile (one run each, not interleaved: an estimate): 196 s text-only against 171 s on the 256K profile with images, so prompts read ~13% slower (1,294 against 1,488 tok/s). Decode was not benched.

**Gemma 4 31B (measured the same day).** The plan expected a text-only twin to buy context there too; it is not needed. With the picture reader still on GPU, `gemma4-31b` holds 262,144 tokens on both cards: a code hidden in a 254,880-token prompt was found (425 s), peak 18.8 / 19.5 GiB (GPU 0 with the desktop / GPU 1). `gemma4-31b-mtp` at 262,144: found as well (504 s), peak 19.3 / 22.5 GiB; a picture is read in 2.2 s and code decodes at 62-67 tok/s (three 600-token replies). Through the router both load with no `retrying without pipeline` and pass tool calls 3/3, so both presets now run at 262k. The 65k limit was set by an estimate of the global-attention cache, never by a measured load.

## Changing things

### Add a model

1. Download the GGUF into `F:\AI\models\llm\<publisher>\<repo>\` (LM Studio does this, or `hf download`).
2. Add a `[name]` section to `presets.ini`. Copy the closest existing section and change `model`, `mmproj` and the sampler lines to the model card's values. `F:\AI\models\llm\HANDOFF.md` §2 explains the flags.
3. Restart the router.
4. Run `F:\AI\llama-serve\test-tool-calls.ps1 -Model <name>` to confirm it can use tools (see below).

### Check that tool calls work

Pi's agent works by calling tools, and each model writes tool calls in its own format that llama.cpp has to recognize. `test-tool-calls.ps1` checks every preset (or `-Model <name>`, `-Runs <n>`): the model must call a `read_file` tool with valid JSON arguments, with no raw tool markup leaking into the reply, and then answer using the tool's result. Run it after editing `presets.ini` or upgrading the llama.cpp build. It is a one-off check, not something that runs on normal requests. Results go to `logs\tool-calls-*.json`; exit code 1 means some run failed.

On 2026-12-09 (build b12977) all 14 presets of that day (13 since the MTP lane `swift-qwen3.8-27b` was removed) passed 3/3, including the thinking and drafter lanes. If a model fails, the usual fix is a corrected chat template for that preset (`chat-template-file = <path to .jinja>`), or a newer llama.cpp build.

Keys are llama-server's command-line flags without the leading `--`. Settings under `[*]` apply to every model. **Never put sampler settings (`temp`, `presence-penalty`, ...) in `[*]`**: thinking and non-thinking modes need different values.

### Models downloaded by Unsloth Studio

Unsloth Studio stores downloads in `F:\AI\models\llm\hub`. Run `F:\AI\llama-serve\link-hub-models.ps1` to preview, then add `-Apply`, to hardlink them into the normal library. Hardlinks use no extra disk.

### Overthinking logit bias (tested 2026-09-28, not adopted)

A -2 logit bias on "wait", "maybe", "however" and similar words (arXiv 2606.00206) shortens thinking. `bench-thinking.ps1` measured it at medium effort on 30 math and 20 coding tasks. On `qwen3.8-27b-dflash2` the paper's 49-token list cut math thinking by 13% (median) and 42% (mean) and kept every answer; coding was unchanged. On the Swift lanes it saved nothing, and unbiased Swift 1.5 already thinks as little as the biased base model. For less thinking, use Swift.

It can't go in `presets.ini` (b10951, and still on b12977, checked 2026-12-08): a `logit-bias` value keeps only its first entry (`466-2,694-2` biases only 466; the `--logit-bias` parser reads one `ID±BIAS` per value, unchanged between the two builds), and a repeated key keeps only the last (the router passes only `694-2` to the child). A client can still send `logit_bias` per request (OpenAI format), which applies every entry.

To try it on another model, add its preset, then run `.\bench-thinking.ps1 -Model <name> -ListTokens` to see which of its tokens would be biased (the words are resolved to that model's own token ids), then `.\bench-thinking.ps1 -Model <name>` for the full A/B (about 1-2 hours for a 27B model).

## When something is wrong

| Symptom | Check |
|---|---|
| Pi lists no llama.cpp models | The router isn't running: start it. |
| A model is suddenly very slow (several times slower than usual) | Another program took GPU memory after it loaded, so Windows moved part of the model into system RAM; the tray says so once. Close that program and load the model again. A model that does not fit when it loads is unloaded with a notice ([Changing a model's settings](#changing-a-models-settings)). |
| Speeds or memory look off after changing a preset | `Select-String -Path F:\AI\llama-serve\logs\server.log -Pattern 'retrying without pipeline'`. Any hit means the model loaded in a degraded mode; the preset needs less context or a different `tensor-split`. |
| A model fails to load | Read the end of `F:\AI\llama-serve\logs\server.log`. The previous boot's log is `server.prev.log`. |
| A router model fails to load while Strata is running | The tray wasn't running to unload Strata. Use **Strata → Unload model** in the tray, or `stop-strata.ps1`, and retry. Strata's own log: `logs\strata.log`; engine log: `F:\AI\strata\terminal\strata-<size>.log`. |
| Port 8410 is busy | Another router is already running (for example one started in a window). Stop it first. |

## Files

| File | Purpose |
|---|---|
| `presets.ini` | The model list and each model's settings. |
| `start-router.ps1` | Starts the router (after stopping ninfer): pinned llama.cpp build, port 8410, logs to `logs\server.log`. |
| `load-settings.json`, `load-settings.ps1`, `write-router-presets.ps1` | The settings a load may change, how they reach each engine, and the preset file the router runs on ([Changing a model's settings](#changing-a-models-settings)). |
| `sync-clients.ps1`, `client-context.ps1` | Pass a saved context on to opencode, VS Code and Pi. |
| `stop-router.ps1` | Stops the router and any loaded model, and waits until their processes have exited. |
| `start-strata.ps1` / `stop-strata.ps1` | Start Strata on port 8411 (after stopping ninfer and unloading the router's model), logging to `logs\strata.log`, and stop it. |
| `start-ninfer.ps1` / `stop-ninfer.ps1` | Start ninfer on port 8412 (Swift Inkling 2 Mini on GPU 1 through ninfer-all) after stopping Strata and the router, logging to `logs\ninfer.log`, and stop it. |
| `memory-saver.ps1` | Lists, closes and reopens background apps for the tray's Memory saver. |
| `unload-router-model.ps1` | Unloads the router's model and waits until its VRAM is free. Strata runs it before every load. |
| `tray\*.cs` | The tray app. It starts and stops the router, Strata and ninfer through the scripts above, and unloads Strata when a router model loads. `LlamaTray.cs` is the menu and engine state, `EngineClients.cs` the status query and Strata's client, `Switchboard.cs` and `TraySwitchboard.cs` the front door, `ModelFinder.cs` and `TrayModelFinder.cs` the model finder, `LoadSettings.cs`, `TrayLoadSettings.cs` and `LoadSettingsDialog.cs` changed settings, `GpuFit.cs` the check that a loaded model fits, `RequestLoop.cs` the listener both use. |
| `model-sources.ps1`, `model-catalog.ps1`, `model-catalog.json`, `web\` | The model finder: the launch-file readers (shared with `sync-opencode.ps1`), the catalog builder, the hand-kept descriptions and speeds, and the page. |
| `install-tray.ps1` | Builds the tray app into `tray\bin\` (with the C# compiler built into Windows, no SDK), adds the Start menu shortcut, points the logon task at it, and launches it. Re-run after editing any `tray\*.cs`. |
| `bench-depth.ps1` | Speed bench at ~2k / 52k / 128k context, for choosing between drafter lanes. Results in `logs\bench-depth-*.txt`. |
| `bench-thinking.ps1` | Thinking-token and accuracy A/B of logit-bias arms (`bench\logit-bias-arms.json`) on math and code tasks (`bench\tasks-*.jsonl`). Results in `logs\bench-thinking-*.txt`. |
| `ask-video.py` | Asks Muse Glimmer 1.5 about a video file ([Asking about a video](#asking-about-a-video)). |
| `test-tool-calls.ps1` | Checks that every model's tool calls parse and round-trip. |
| `link-hub-models.ps1` | Hardlinks Unsloth Studio downloads into the library. |
| `docs/ubuntu-setup.md`, `plans/ubuntu-dual-boot.md` | Guide and plan for an Ubuntu 26.04 dual boot on the spare NVMe, to measure Strata on Linux. |

Why port 8410: 8080 is taken by signal-cli in WSL, and the club-3090 WSL stack uses 8020-8213. Pi finds the router through the user environment variable `LLAMA_BASE_URL=http://127.0.0.1:8410/v1`.

The llama.cpp build lives in `F:\AI\llama.cpp\b13494\`. To upgrade, unzip a new build next to it, A/B it with `start-router.ps1 -Build <folder>` (one boot), change the `$Build` default once the checks pass, then delete the old build.
