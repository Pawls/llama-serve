# Tests for usage-report.ps1 on a fixture usage log in a temp folder: two clients, two models, a record without usage,
# a client that left, a rolled .1 file, one record older than the default week and one line that is not JSON. Expected
# numbers are worked out by hand. Run by test-model-finder.ps1; exits 1 when a check fails.
$ErrorActionPreference = 'Stop'
$Script = Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'usage-report.ps1'
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    if ("$Actual" -ceq "$Expected") { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected '$Expected'`n        actual   '$Actual'"; $script:Failures++ }
}

# Noon local time, so that grouping by local day does not depend on when this runs.
function Line($DaysAgo, $Client, $Model, $Status, $Wait, $Prompt, $Completion, $Speed) {
    [ordered]@{
        time = (Get-Date).Date.AddDays(-$DaysAgo).AddHours(12).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
        client = $Client; agent = $null; model = $Model; engine = 'router'; entry = $Model; stream = $false
        status = $Status; wait_s = $Wait; total_s = 1.0
        prompt_tokens = $Prompt; completion_tokens = $Completion; decode_tps = $Speed
    } | ConvertTo-Json -Compress
}

# One group's numbers: requests, errors, prompt, completion, rows without usage, median wait, median decode speed.
function Numbers($Rows, $By, $Group) {
    $row = @($Rows) | Where-Object { $_.$By -eq $Group }
    ($row.requests, $row.errors, $row.prompt_tokens, $row.completion_tokens, $row.no_usage, $row.median_wait_s, $row.median_decode_tps) -join ' | '
}

$logs = Join-Path ([IO.Path]::GetTempPath()) "usage-report-test-$PID"
New-Item -ItemType Directory -Force $logs | Out-Null
try {
    Set-Content (Join-Path $logs 'switchboard-usage.1.jsonl') @(
        Line 10 '10.0.0.2' 'model-a' 200 9 999 99 99
        Line 1 '10.0.0.2' 'model-b' 'switch_failed' 4 $null $null $null
        Line 1 '10.0.0.2' 'model-a' 200 2 7 3 10
    )
    Set-Content (Join-Path $logs 'switchboard-usage.jsonl') @(
        Line 0 '10.0.0.1' 'model-a' 200 0.5 100 10 20
        Line 0 '10.0.0.1' 'model-b' 200 30 $null $null $null
        Line 1 '10.0.0.2' 'model-a' 'client_left' $null $null $null $null
        '{"time":"2026-'
        Line 0 '10.0.0.1' 'model-a' 200 1.5 300 30 40
    )

    $warnings = @()
    $rows = @(& $Script -LogDir $logs -PassThru -WarningVariable +warnings -WarningAction SilentlyContinue)
    Check 'grouped by client by default' (($rows.client) -join ',') '10.0.0.1,10.0.0.2'
    Check 'first client' (Numbers $rows client '10.0.0.1') '3 | 0 | 400 | 40 | 1 | 1.5 | 30'
    Check 'second client, with the rolled file and without last week' (Numbers $rows client '10.0.0.2') '3 | 2 | 7 | 3 | 2 | 3 | 10'
    Check 'one warning for the line that is not JSON' $warnings.Count 1
    Check 'and it names the file and line' ($warnings[0].Message -match 'switchboard-usage\.jsonl line 4\b') $true

    $rows = @(& $Script -LogDir $logs -By model -PassThru -WarningAction SilentlyContinue)
    Check 'first model' (Numbers $rows model 'model-a') '4 | 1 | 407 | 43 | 1 | 1.5 | 20'
    Check 'second model, with no decode speed' (Numbers $rows model 'model-b') '2 | 1 | 0 | 0 | 2 | 17 | '

    $rows = @(& $Script -LogDir $logs -By day -PassThru -WarningAction SilentlyContinue)
    $today = (Get-Date).ToString('yyyy-MM-dd')
    $yesterday = (Get-Date).AddDays(-1).ToString('yyyy-MM-dd')
    Check 'days, oldest first' (($rows.day) -join ',') "$yesterday,$today"
    Check 'today' (Numbers $rows day $today) '3 | 0 | 400 | 40 | 1 | 1.5 | 30'

    $rows = @(& $Script -LogDir $logs -Days 30 -PassThru -WarningAction SilentlyContinue)
    Check '-Days reaches further back' (Numbers $rows client '10.0.0.2') '4 | 2 | 1006 | 102 | 2 | 4 | 54.5'

    $table = & $Script -LogDir $logs -WarningAction SilentlyContinue | Out-String -Width 200
    Check 'without -PassThru it prints one row per group' ([regex]::Matches($table, '(?m)^10\.0\.0\.').Count) 2

    $edge = Join-Path $logs 'edge'
    New-Item -ItemType Directory $edge | Out-Null
    $lastNight = (Get-Date).Date.AddSeconds(-1).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ss.fffZ')
    Set-Content (Join-Path $edge 'switchboard-usage.jsonl') @(
        Line 0 '10.0.0.3' 'model-a' 200 0.0 1 1 0
        "{`"time`":`"$lastNight`",`"client`":`"10.0.0.4`",`"status`":200}"
    )
    $rows = @(& $Script -LogDir $edge -PassThru)
    Check 'a median of zero is zero' (Numbers $rows client '10.0.0.3') '1 | 0 | 1 | 1 | 0 | 0 | 0'
    $rows = @(& $Script -LogDir $edge -By day -Days 1 -PassThru)
    Check 'by day, -Days counts whole days from midnight' (($rows.day) -join ',') $today

    $empty = Join-Path $logs 'none'
    $warnings = @()
    $rows = @(& $Script -LogDir $empty -PassThru -WarningVariable +warnings -WarningAction SilentlyContinue)
    Check 'no log yet gives no rows' $rows.Count 0
    Check 'and says so' $warnings.Count 1
}
finally { Remove-Item -Recurse -Force $logs }

if ($script:Failures) { Write-Host "$script:Failures failed"; exit 1 }
