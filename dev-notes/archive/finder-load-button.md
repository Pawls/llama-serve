# Plan: a Load button on the model finder page

_Archived 2026-11-30: S1 shipped; the arc is complete._

> **Flow:** lean
>
> **Why:** the model finder (port 8407) lists every preset, Strata size and ninfer profile but cannot start one. Paul
> wants to pick a model on the laptop and load it there (2026-11-30). The page has no token and stays read-only; the
> button calls the front door (port 8409), which already switches engines and is token-protected
> ([dev-notes/archive/switchboard.md](./switchboard.md)).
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
> **Next:** none, arc complete
>
> **Branch:** `feat/finder-load-button` (one PR)

- [~~S1 — Load button from front door to page~~ — SHIPPED 2026-11-30](#s1)

## Traps

- C# 5 in the tray: no string interpolation, no `?.`.
- The catalog's entry id is the router preset id, Strata's `-Model` script name and ninfer's `-Model` script name,
  not the model id the engine reports; two Strata entries (`inkling-2-mini-sq-20` and its `-gpu1` config) share a
  model id and the second has no tray size, so it cannot be loaded from the page.
- A preflight (`OPTIONS`) carries no token; it is answered before the token check, and only for the finder's origin.
- Editing the tray means `install-tray.ps1`, which restarts Paul's tray (say so). Do not drive a real load: it
  takes the GPUs.

### ~~S1 — Load button from front door to page~~ — SHIPPED 2026-11-30 {#s1}

Shipped: `POST /switchboard/load` and `loads` in the front door status, CORS for the finder page only, `front_door` in `status.json`, and a Load button with a token dialog on the page. No real engine was loaded (Paul's click); the live front door was checked for the preflight, 401 and 404. Body: [finder-load-button_SHIPPED.md](./finder-load-button_SHIPPED.md#s1).
