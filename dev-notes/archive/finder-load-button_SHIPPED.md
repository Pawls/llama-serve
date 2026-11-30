# Shipped slices: a Load button on the model finder page

Bodies moved out of [the plan](./finder-load-button.md).

### ~~S1 — Load button from front door to page~~ — SHIPPED 2026-11-30 {#s1}

**Status:** shipped 2026-11-30 on `feat/finder-load-button`.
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

- [x] Red tests committed first: front-door load (401, 400, 404, 202 then `ready`, failure, no double start, `Busy`,
  entry-id lookup) and CORS (allowed origin, other origin, preflight); page rules (`loadKey`, `loadBlocker`).
- [x] Origin test box: an `Origin` of another port, another host and `null` get no CORS headers (mutation-checked).
- [x] Entry-id box: a Strata entry id differing from its model id, and a ninfer id equal to a router model id, each reach their own target.
- [x] Status box: a failed background load reports its error in `loads` with no client connected.
- [x] 401 box: the page's token path is covered by a browser run against a fake front door (wrong token, then right token).
- [x] `.\test-switchboard.ps1`, `.\test-model-finder.ps1` pass; no regression in the existing front-door tests.
- [x] `install-tray.ps1` runs; the live front door answers `OPTIONS` with the finder's origin and 401 to a no-token `POST /switchboard/load` (nothing is loaded).
- [x] README.md and AGENTS.md updated: the page can load models through the front door.
