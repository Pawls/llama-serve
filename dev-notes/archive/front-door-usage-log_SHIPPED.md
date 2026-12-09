# Shipped slices

From [front-door-usage-log.md](./front-door-usage-log.md).

## S1 — Usage records for every front-door reply {#s1}

**Status:** shipped 2026-12-09.
- **Ruling:** tokens are matched by field name (the last `prompt_tokens` / `completion_tokens` in the kept tail), not
  by the decided `"usage"\s*:\s*\{[^{}]*\}`. Why: Strata, and likely llama.cpp, nest `prompt_tokens_details` inside
  `usage`, so that pattern never matches. If wrong: another field of the same name later in a reply would be read.
- **Ruling:** `input_tokens` / `output_tokens` count too (`/v1/messages`, `/v1/responses`). Why: Claude agents use the
  front door. If wrong: nothing to undo; a long Anthropic stream whose `message_start` has left the tail still reads
  null input.
- **Ruling:** `status` is the engine's status even when a 200 had already gone out, and 500 when the engine or the
  front door throws. Why: S2 counts non-200 as errors. If wrong: it differs from what the client received.
- **Ruling:** `wait_s` is null when the client left before the engine was ready; `model` is the id as the front door
  lists it, whatever case the client sent. Why: neither is decided above. If wrong: one line each.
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

- [x] Red tests first, committed before the change: a non-streamed reply with `usage` gives one record with its
      tokens; a streamed reply whose final `data:` chunk carries `usage` and `timings` gives the tokens and
      `decode_tps`; a reply without usage gives null tokens.
- [x] Stream box: a test proves the first chunk reaches the client before the fake engine sends the last one (the
      existing pass-through test pattern), with the capture in place.
- [x] Sink box: a usage callback that throws does not change the reply the client gets.
- [x] Aborted box: a client that disconnects mid-stream gives a record with `status` `client_left`; a switch
      failure gives `switch_failed`.
- [x] Privacy box: a test sends a body containing a marker string and the token, and asserts neither appears in
      the serialized record.
- [x] Rotation box: the writer is a static `UsageFile.Append(string path, Dictionary<string, object> record, long
      limitBytes)` in `Switchboard.cs` (the tests compile that file, not `TraySwitchboard.cs`); the tray's callback
      calls it with 10 MiB. A test with a 200-byte limit shows the roll to `.1.jsonl` and the fresh file.
- [x] Per-engine check: for each engine that is already loaded, one non-streamed and one streamed request straight
      to its port (`max_tokens` 8) shows whether it sends `usage` and `timings`; record the answer per engine in
      README. Skip unloaded engines and say which.
      (2026-12-09: none was loaded, so all of router, Strata and ninfer were skipped; no answer recorded.)
- [x] `test-switchboard.ps1` and `test-model-finder.ps1` pass; `install-tray.ps1` run; README § Using the front door
      and AGENTS.md (front door bullet) name the file, its fields and that it holds no prompt text.

Cancel if Paul decides against it; nothing else depends on this plan.

## S2 — usage-report.ps1 {#s2}

**Status:** shipped 2026-12-09.
- **Ruling:** the rows are objects behind `-PassThru` and a table without it; days are local dates; `-LogDir` points
  the tests at a fixture. Why: not decided above. If wrong: a few lines of the script.
**Touches:** usage-report.ps1 (new), tray/tests/usage-report.tests.ps1 (new), test-model-finder.ps1 (runs it),
README.md
**After:** S1
**Seam:** `usage-report.ps1` on a fixture `.jsonl`.

- `.\usage-report.ps1 [-Days 7] [-By client|model|day]` reads `logs\switchboard-usage.jsonl` and its `.1` file and
  prints one row per group: requests, errors (any non-200 `status`), prompt and completion tokens summed (null
  counted as 0, with a count of rows missing usage), median `wait_s`, median `decode_tps`. Default `-By client`.
- Script style per AGENTS.md § Working in this repo (header with usage, `$ErrorActionPreference = 'Stop'`).

- [x] Red tests first on a fixture with two clients, two models, one record without usage and one `client_left`,
      expected sums worked out by hand in the test.
- [x] A malformed line is skipped with a warning naming its line number, not a failure.
- [x] `test-model-finder.ps1` runs the new tests; README documents the command.
