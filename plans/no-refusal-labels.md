# No-refusal labels and a tidier tray menu

> Paul could not tell which models are "no refusal" ones in the model finder, and asked for the tray menu to say so too
> and to be reorganized. Sign-off: the flagged model is tagged in both places, every menu action that existed still
> exists, `test-model-finder.ps1` and `test-switchboard.ps1` pass.
> **Review focus:** an uncensored model added later without the flag (guard test); menu items that the old menu
> disabled or hid staying so at their new place.
> **Next:** the checklist below. **Branch:** `feat/no-refusal-labels`. **Flow:** lean

## No-refusal tags and the new menu · Sonnet 5.5 / medium {#a1}

**Status:** in progress.
**Touches:** `model-catalog.json`, `model-catalog.ps1`, `web/`, `tray/LlamaTray.cs`, README, AGENTS.md.
**Seam:** the built catalog (`model-catalog.ps1`) and the page's exported filter rules; the menu is checked by screenshot.

- [ ] `noRefusals` on the catalog row, carried into the built catalog; guard: an entry whose file names say
  uncensored, abliterated or heretic must have it
- [ ] Finder: a "no refusals" badge and a filter
- [ ] Tray: the same tag on router, Strata and ninfer items
- [ ] Tray: one row per engine with its state and a submenu; settings, logs and files folded away
- [ ] Menu rendered from a compiled build and looked at; both test scripts pass
