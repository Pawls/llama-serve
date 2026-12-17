# Which engines report tokens to the usage log

**Done 2026-12-17:** all three send both; README § Using the front door has the detail.

Opened 2026-12-09. The front door's usage log takes tokens from a reply's `usage` and decode speed from
`timings.predicted_per_second`; no engine was loaded when it was built, so this is untested against the real servers.

Once an engine is loaded (do not load one for this), send it one non-streamed and one streamed request straight to its
port (8410, 8411 or 8412, `max_tokens` 8), and add to README § Using the front door which of router, Strata and ninfer
send `usage` and `timings`. Lines already in `logs\switchboard-usage.jsonl` answer it for engines used through the
front door. Done when all three are listed; then move this file to `dev-notes/archive/`.
