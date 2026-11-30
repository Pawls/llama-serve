# Plan: a Load button on the model finder page

> **Flow:** lean
>
> **Why:** the model finder (port 8407) lists every preset, Strata size and ninfer profile but cannot start one. Paul
> wants to pick a model on the laptop and load it there (2026-11-30). The page has no token and stays read-only; the
> button calls the front door (port 8409), which already switches engines and is token-protected
> ([dev-notes/archive/switchboard.md](../dev-notes/archive/switchboard.md)).
>
> **Done means:** from a browser on another machine, with the front door on and Share on the network ticked, a Load
> button on a row asks for the front-door token once, starts that router preset, Strata size or ninfer profile, shows
> it loading, then shows the **loaded** marker; a refusal or failure shows its reason in the row. Page rules and the
> front door's new routes are tested without a GPU. README.md § Using the model finder and § Using the front door
> and AGENTS.md say the page is no longer read-only.
>
> **Review focus:** a CORS rule that lets a page from another origin drive the front door (S1: origin test box) ·
> two Strata sizes or two engines sharing a model id, so the button starts the wrong one (S1: entry-id box) ·
> a load that outlives the browser tab and then fails with nobody watching (S1: status box) · a token kept in the
> browser that the front door has since rotated (S1: 401 box) · the real tray's menu and GPUs are not driven
> (no owner: loading a model takes the GPUs from Paul's work, so the end-to-end click is his).
>
> **Next:** S1, Load button from front door to page
>
> **Branch:** `feat/finder-load-button`

- [S1 — Load button from front door to page](#s1)

## Traps

- C# 5 in the tray: no string interpolation, no `?.`.
- The catalog's entry id is the router preset id, Strata's `-Model` script name and ninfer's `-Model` script name,
  not the model id the engine reports; two Strata entries (`inkling-2-mini-sq-20` and its `-gpu1` config) share a
  model id and the second has no tray size, so it cannot be loaded from the page.
- A preflight (`OPTIONS`) carries no token; it is answered before the token check, and only for the finder's origin.
- Editing the tray means `install-tray.ps1`, which restarts Paul's tray (say so). Do not drive a real load: it
  takes the GPUs.

### S1 — Load button from front door to page · Sonnet 5.5 / medium {#s1}

**Status:** not started.
**Touches:** `tray/Switchboard.cs`, `tray/TraySwitchboard.cs` (the `SwitchTarget` entry id, `front_door` in
`EngineStatus`), `tray/tests/SwitchboardTests.cs`, `test-switchboard.ps1`, `web/model-finder.js`,
`web/model-finder.html`, `web/model-finder.test.mjs`, README.md, AGENTS.md.
**After:** none
**Seam:** the front door's HTTP routes (`tray/tests/SwitchboardTests.cs`) and the page's exported rules
(`web/model-finder.test.mjs`).

Design, all decided:

- `SwitchTarget` gains `EntryId` (last optional constructor argument, default the model id): the catalog's entry id.
  `BuildSwitchTargets` passes the preset id, `StrataSize.Script` and `NinferModel.Script`.
- `POST /switchboard/load` with `{"engine":"strata","id":"swift-iq3_s"}` (token required). 400 on bad JSON or a missing
  field, 404 naming the pair when no target matches, otherwise **202** `{"state":"loading"}` at once; the switch runs in
  the background through `PrepareAsync` and releases its slot when the engine answers (so `Busy` covers it). A second
  load of the same pair while one runs starts nothing new and answers 202 too.
- `GET /switchboard/status` gains `loads`: `{"<engine>/<id>": {"state":"loading"|"ready"|"failed","error":"..."}}`,
  kept until the next load of that pair.
- CORS: a request whose `Origin` is `http://<the Host header's host>:8407` (`ModelFinder.Port`) gets
  `Access-Control-Allow-Origin` (echoed) and `Vary: Origin`; `OPTIONS` from it is answered 204 before the token check
  with `Allow-Headers: Authorization, Content-Type`, `Allow-Methods: GET, POST, OPTIONS`. Any other origin gets no CORS
  headers and an `OPTIONS` falls through to 401.
- `EngineStatus` gains `front_door`: `"network"`, `"local"` or null.
- Page: each row without the loaded marker has a Load button. The front door is `location.protocol//location.hostname:8409`.
  The token is asked in a `<dialog>` once and kept in `localStorage` (`model-finder.token`); a 401 drops it and asks
  again once. After a 202 the page polls `/switchboard/status` every 2 s until the pair is not `loading`, then reads
  `status.json` at once. A failure shows in the row. `loadBlocker(entry, status, hostname)` (pure) disables the button
  with a reason when `front_door` is null, when it is `"local"` and the page is not on a loopback host, or when
  `reserve_gpu0` is on and the entry needs both GPUs. A header button forgets the token.

- [ ] Red tests committed first: front-door load (401, 400, 404, 202 then `ready`, failure, no double start, `Busy`,
  entry-id lookup) and CORS (allowed origin, other origin, preflight); page rules (`loadKey`, `loadBlocker`).
- [ ] Origin test box: an `Origin` of another port, another host and `null` get no CORS headers (mutation-checked).
- [ ] Entry-id box: a Strata entry id differing from its model id, and a ninfer id equal to a router model id, each reach their own target.
- [ ] Status box: a failed background load reports its error in `loads` with no client connected.
- [ ] 401 box: the page's token path is covered by a browser run against a fake front door (wrong token, then right token).
- [ ] `.\test-switchboard.ps1`, `.\test-model-finder.ps1` pass; no regression in the existing front-door tests.
- [ ] `install-tray.ps1` runs; the live front door answers `OPTIONS` with the finder's origin and 401 to a no-token `POST /switchboard/load` (nothing is loaded).
- [ ] README.md and AGENTS.md updated: the page can load models through the front door.
