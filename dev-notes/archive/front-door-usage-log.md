# Plan: a usage log for the front door

Archived 2026-12-09: both slices shipped.

> **Why:** the front door (port 8409, [tray/Switchboard.cs](../../tray/Switchboard.cs)) answers the laptop, Claude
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
> **Next:** none, arc complete
>
> **Branch:** `feat/front-door-usage-log`, one PR for the arc
>
> **Flow:** lean

- [~~S1 — Usage records for every front-door reply~~ — SHIPPED 2026-12-09](#s1)
- [~~S2 — usage-report.ps1~~ — SHIPPED 2026-12-09](#s2)

## ~~S1 — Usage records for every front-door reply~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-09 {#s1}

Each forwarded request now adds a line to `logs\switchboard-usage.jsonl`; the per-engine check found no engine loaded.
Body and rulings: [front-door-usage-log_SHIPPED.md](./front-door-usage-log_SHIPPED.md#s1).

## ~~S2 — usage-report.ps1~~ · Sonnet 5.5 / medium — SHIPPED 2026-12-09 {#s2}

`.\usage-report.ps1` sums the log by client, model or day.
Body and rulings: [front-door-usage-log_SHIPPED.md](./front-door-usage-log_SHIPPED.md#s2).
