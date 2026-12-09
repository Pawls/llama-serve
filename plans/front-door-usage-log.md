# Plan: a usage log for the front door

> **Why:** the front door (port 8409, [tray/Switchboard.cs](../tray/Switchboard.cs)) answers the laptop, Claude
> agents and anything else holding the token, but nothing recorded who asked for which model, how much it read and
> wrote, or how long it waited for an engine switch. `logs\switchboard.log` has only switch events. This is the one
> idea from the LiteLLM comparison (2026-12-06) worth taking: per-request records, without a second proxy. Paul gave
> the go on 2026-12-09.
>
> **Done means:** every reply the front door forwards appends one JSON line to `logs\switchboard-usage.jsonl`
> (client, model, engine, timings, tokens when the engine reports them); no prompt, reply text or token is ever
> written; a script summarizes the file by client, model and day; README and AGENTS name both.
>
> **Review focus:** a streamed reply delayed or buffered by the usage capture (S1: stream box) · a write failure
> or a full disk breaking a reply (S1: sink box) · the file growing without bound (S1: rotation box) · a request
> body or the bearer token reaching the file (S1: privacy box) · a client that leaves mid-stream leaving no record
> (S1: aborted box).
>
> **Next:** S2 — usage-report.ps1
>
> **Branch:** `feat/front-door-usage-log`, one PR for the arc
>
> **Flow:** lean

- [~~S1 — Usage records for every front-door reply~~ — SHIPPED 2026-12-09](#s1)
- [S2 — usage-report.ps1](#s2)

## Traps

- **Never call the front door to test** (AGENTS.md § Strata): it can start Strata or ninfer and take the GPUs. The
  switchboard tests use fake engines.
- The tray compiles with the .NET Framework `csc.exe` (C# 5: no string interpolation, no `?.`).
- Do not add `stream_options.include_usage` or change any byte of a request or reply: the front door passes
  streams through unchanged (switchboard plan's stream box). An engine that sends no usage gets `null` tokens.

## ~~S1 — Usage records for every front-door reply~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-09 {#s1}

Each forwarded request now adds a line to `logs\switchboard-usage.jsonl`; the per-engine check found no engine loaded.
Body and rulings: [front-door-usage-log_SHIPPED.md](./front-door-usage-log_SHIPPED.md#s1).

## S2 — usage-report.ps1 · Sonnet 5.5 / medium {#s2}

**Status:** not started.
**Touches:** usage-report.ps1 (new), tray/tests/usage-report.tests.ps1 (new), test-model-finder.ps1 (runs it),
README.md
**After:** S1
**Seam:** `usage-report.ps1` on a fixture `.jsonl`.

- `.\usage-report.ps1 [-Days 7] [-By client|model|day]` reads `logs\switchboard-usage.jsonl` and its `.1` file and
  prints one row per group: requests, errors (any non-200 `status`), prompt and completion tokens summed (null
  counted as 0, with a count of rows missing usage), median `wait_s`, median `decode_tps`. Default `-By client`.
- Script style per AGENTS.md § Working in this repo (header with usage, `$ErrorActionPreference = 'Stop'`).

- [ ] Red tests first on a fixture with two clients, two models, one record without usage and one `client_left`,
      expected sums worked out by hand in the test.
- [ ] A malformed line is skipped with a warning naming its line number, not a failure.
- [ ] `test-model-finder.ps1` runs the new tests; README documents the command.
