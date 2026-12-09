# Plan: a usage log for the front door

> **Why:** the front door (port 8409, [tray/Switchboard.cs](../tray/Switchboard.cs)) answers the laptop, Claude
> agents and anything else holding the token, but nothing records who asked for which model, how much it read and
> wrote, or how long it waited for an engine switch. `logs\switchboard.log` has only switch events. This is the one
> idea from the LiteLLM comparison (2026-12-06) worth taking: per-request records, without a second proxy. Paul has
> not decided to build it; this plan is the spec if he does.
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
> **Next:** S1 — usage records for every front-door reply (go given 2026-12-09)
>
> **Branch:** `feat/front-door-usage-log`, one PR for the arc
>
> **Flow:** lean

- [S1 — Usage records for every front-door reply](#s1)
- [S2 — usage-report.ps1](#s2)

## Traps

- **Never call the front door to test** (AGENTS.md § Strata): it can start Strata or ninfer and take the GPUs. The
  switchboard tests use fake engines; the per-engine check in S1 sends one short request straight to an engine that
  is *already loaded* on 8410-8412, and skips any engine that is not.
- The tray compiles with the .NET Framework `csc.exe` (C# 5: no string interpolation, no `?.`). Run
  `install-tray.ps1` after S1 and say that it restarts the tray.
- Do not add `stream_options.include_usage` or change any byte of a request or reply: the front door passes
  streams through unchanged (switchboard plan's stream box). An engine that sends no usage gets `null` tokens.

## S1 — Usage records for every front-door reply · Sonnet 5.5 / medium {#s1}

**Status:** not started.
**Touches:** tray/Switchboard.cs, tray/TraySwitchboard.cs, tray/tests/SwitchboardTests.cs, README.md, AGENTS.md
**After:** none
**Seam:** the `Switchboard` HTTP surface with a fake host and fake engines (`test-switchboard.ps1`), capturing records
through the new constructor callback.

Design (decided):

- `Switchboard` takes a second callback, `Action<Dictionary<string, object>> usage`, beside `log`. The tray passes one
  that calls `UsageFile.Append` (rotation box) for `logs\switchboard-usage.jsonl`: it serializes the record with
  `JavaScriptSerializer` and appends one line under a lock. `Switchboard` calls the callback inside a try/catch that
  `log`s the error, so a failed write never fails a reply. When the file passes the limit before a write, it is
  renamed to `switchboard-usage.1.jsonl` (replacing an older one) and a new file starts.
- A record is made in `ServeAsync` for every request that reached it, in a `finally`, so errors, switch failures and
  a client that leaves mid-stream are recorded too. Fields, in this order:
  `time` (UTC ISO 8601, request start), `client` (`request.RemoteEndPoint.Address`), `agent` (`User-Agent`, cut to
  80 characters, or null), `model` (the front-door id the request named, or null for a model-less request),
  `engine`, `entry` (`target.EntryId`), `stream` (bool), `status` (HTTP status sent, or `"switch_failed"`,
  `"client_left"`), `wait_s` (from request start until `PrepareAsync` returned, 0.1 s), `total_s` (to the last byte),
  `prompt_tokens`, `completion_tokens` (from the reply's `usage`, else null), `decode_tps` (llama.cpp's
  `timings.predicted_per_second` when present, else null).
- Capture: `ForwardAsync` keeps the last 64 KiB of the bytes it copies (a ring the copy loop fills; the write to the
  client happens first, so no byte waits on the capture). After the copy, the last match of
  `"usage"\s*:\s*\{[^{}]*\}` in that tail is parsed with `JavaScriptSerializer` for `prompt_tokens` and
  `completion_tokens`, and the last `"predicted_per_second"\s*:\s*([0-9.]+)` for `decode_tps`. No other parsing.
- Nothing else of the request or reply is kept: no body, no messages, no `Authorization` or `x-api-key`.

- [ ] Red tests first, committed before the change: a non-streamed reply with `usage` gives one record with its
      tokens; a streamed reply whose final `data:` chunk carries `usage` and `timings` gives the tokens and
      `decode_tps`; a reply without usage gives null tokens.
- [ ] Stream box: a test proves the first chunk reaches the client before the fake engine sends the last one (the
      existing pass-through test pattern), with the capture in place.
- [ ] Sink box: a usage callback that throws does not change the reply the client gets.
- [ ] Aborted box: a client that disconnects mid-stream gives a record with `status` `client_left`; a switch
      failure gives `switch_failed`.
- [ ] Privacy box: a test sends a body containing a marker string and the token, and asserts neither appears in
      the serialized record.
- [ ] Rotation box: the writer is a static `UsageFile.Append(string path, Dictionary<string, object> record, long
      limitBytes)` in `Switchboard.cs` (the tests compile that file, not `TraySwitchboard.cs`); the tray's callback
      calls it with 10 MiB. A test with a 200-byte limit shows the roll to `.1.jsonl` and the fresh file.
- [ ] Per-engine check: for each engine that is already loaded, one non-streamed and one streamed request straight
      to its port (`max_tokens` 8) shows whether it sends `usage` and `timings`; record the answer per engine in
      README. Skip unloaded engines and say which.
- [ ] `test-switchboard.ps1` and `test-model-finder.ps1` pass; `install-tray.ps1` run; README § Using the front door
      and AGENTS.md (front door bullet) name the file, its fields and that it holds no prompt text.

Cancel if Paul decides against it; nothing else depends on this plan.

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
