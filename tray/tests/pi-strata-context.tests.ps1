# Tests for clients\pi\strata-context.ts: Pi in RPC mode with a temp agent folder whose strata provider points at a
# fake Strata /health on a scratch port; get_state then reports the active model's context window. No model loads and
# no request reaches a real engine. Run by test-model-finder.ps1; skipped when pi is not installed; exits 1 when a
# check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$Extension = Join-Path $Root 'clients\pi\strata-context.ts'
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    if ("$Actual" -ceq "$Expected") { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected '$Expected'`n        actual   '$Actual'"; $script:Failures++ }
}

if (-not (Get-Command pi -ErrorAction SilentlyContinue)) { Write-Host '  skip  pi is not on the PATH'; exit 0 }

$Port = 18411
$agentDir = Join-Path ([IO.Path]::GetTempPath()) "pi-strata-context-test-$PID"
New-Item -ItemType Directory -Force $agentDir | Out-Null
Set-Content (Join-Path $agentDir 'models.json') @"
{ "providers": { "strata": { "baseUrl": "http://127.0.0.1:$Port/v1", "api": "openai-completions", "apiKey": "none",
  "compat": { "maxTokensField": "max_tokens" },
  "models": [
    { "id": "shared-id", "name": "Shared", "contextWindow": 1048576, "maxTokens": 65536, "reasoning": true, "input": ["text", "image"] },
    { "id": "other-id", "name": "Other", "contextWindow": 98304, "maxTokens": 65536, "reasoning": false, "input": ["text"] } ] } } }
"@

# Answers every request with a /health body until stopped: the first with $Body, later ones with $Later when given.
function Start-FakeStrata([string]$Body, [string]$Later = $Body) {
    $listener = [System.Net.HttpListener]::new()
    $listener.Prefixes.Add("http://127.0.0.1:$Port/")
    $listener.Start()
    $job = Start-ThreadJob {
        param($listener, $body, $later)
        while ($listener.IsListening) {
            try { $context = $listener.GetContext() } catch { break }
            $bytes = [Text.Encoding]::UTF8.GetBytes($body)
            $body = $later
            $context.Response.ContentType = 'application/json'
            $context.Response.OutputStream.Write($bytes, 0, $bytes.Length)
            $context.Response.Close()
        }
    } -ArgumentList $listener, $Body, $Later
    [pscustomobject]@{ Listener = $listener; Job = $job }
}
function Stop-FakeStrata($Fake) { $Fake.Listener.Stop(); $Fake.Job | Remove-Job -Force }

# The active model as Pi reports it after start-up, with the extension loaded and no other one. -AfterPrompt sends
# a prompt first and waits for its handlers; the fake has no chat endpoint, so the prompt itself fails.
function Get-PiModel([string]$Model, [switch]$AfterPrompt) {
    # A pipeline hands a native command its input only when the block ends, so the lines are written by hand.
    $start = [Diagnostics.ProcessStartInfo]::new('pwsh')
    foreach ($a in '-NoProfile', '-Command', "pi --mode rpc --no-session --provider strata --model $Model -ne -e '$Extension'") { $start.ArgumentList.Add($a) }
    $start.RedirectStandardInput = $start.RedirectStandardOutput = $start.RedirectStandardError = $true
    $start.Environment['PI_CODING_AGENT_DIR'] = $agentDir
    $start.Environment['PI_OFFLINE'] = '1'
    $pi = [Diagnostics.Process]::Start($start)
    $null = $pi.StandardError.ReadToEndAsync()
    $reading = $pi.StandardOutput.ReadToEndAsync()
    if ($AfterPrompt) { $pi.StandardInput.WriteLine('{"id":"0","type":"prompt","message":"hi"}'); Start-Sleep -Seconds 5 }
    $pi.StandardInput.WriteLine('{"id":"1","type":"get_state"}')
    $pi.StandardInput.Close()
    if (-not $pi.WaitForExit(60000)) { $pi.Kill($true) }
    $out = $reading.Result -split "`n" | Where-Object { $_ -match '"get_state"' }
    ($out | ForEach-Object { $_ | ConvertFrom-Json } | Where-Object command -eq 'get_state').data.model
}

try {
    $fake = Start-FakeStrata '{"status":"ok","max_context":262144,"model":"shared-id"}'
    try {
        $model = Get-PiModel 'shared-id'
        Check 'the loaded size''s context replaces the entry''s 1M' $model.contextWindow 262144
        Check 'the rest of the entry is kept' "$($model.maxTokens) $($model.reasoning) $($model.input -join ',') $($model.compat.maxTokensField)" '65536 True text,image max_tokens'
        # /health names the loaded model; with another one active its size says nothing.
        Check 'another model''s entry is left alone' (Get-PiModel 'other-id').contextWindow 98304
    }
    finally { Stop-FakeStrata $fake }

    # A window above the entry's is taken too: /health is what the server will enforce.
    $fake = Start-FakeStrata '{"status":"ok","max_context":524288,"model":"other-id"}'
    try { Check 'a larger loaded size raises the window' (Get-PiModel 'other-id').contextWindow 524288 }
    finally { Stop-FakeStrata $fake }

    # Paul starts another size while Pi stays open: the next prompt reads /health again.
    $fake = Start-FakeStrata '{"status":"ok","max_context":1048576,"model":"shared-id"}' '{"status":"ok","max_context":262144,"model":"shared-id"}'
    try { Check 'a size change is seen at the next prompt' (Get-PiModel 'shared-id' -AfterPrompt).contextWindow 262144 }
    finally { Stop-FakeStrata $fake }

    $fake = Start-FakeStrata '{"status":"ok","max_context":0,"model":"shared-id"}'
    try { Check 'a size not loaded yet (0) changes nothing' (Get-PiModel 'shared-id').contextWindow 1048576 }
    finally { Stop-FakeStrata $fake }

    Check 'Strata not running changes nothing' (Get-PiModel 'shared-id').contextWindow 1048576
}
finally { Remove-Item -Recurse -Force $agentDir -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$($script:Failures) check(s) failed"; exit 1 }
Write-Host 'All pi-strata-context checks passed.'
