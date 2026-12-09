# Summarizes the front door's usage log, logs\switchboard-usage.jsonl and the .1 file before it: one row per caller,
# model or day, with requests, errors (any status other than 200), prompt and completion tokens, how many requests
# came without token counts, and the median wait and decode speed.
#
#   .\usage-report.ps1                       # the last 7 days, by client
#   .\usage-report.ps1 -Days 30 -By model    # by client, model or day (local dates, whole days)
#
# -PassThru gives the rows as objects instead of a table. -LogDir reads another folder.
[CmdletBinding()]
param(
    [int]$Days = 7,
    [ValidateSet('client', 'model', 'day')][string]$By = 'client',
    [string]$LogDir = (Join-Path $PSScriptRoot 'logs'),
    [switch]$PassThru
)
$ErrorActionPreference = 'Stop'

$files = 'switchboard-usage.1.jsonl', 'switchboard-usage.jsonl' | ForEach-Object { Join-Path $LogDir $_ } |
    Where-Object { Test-Path -LiteralPath $_ }
if (-not $files) {
    Write-Warning "No usage log in $LogDir yet: the front door writes it."
    return
}

# By day the window starts at a local midnight, so the oldest row is a whole day.
$since = if ($By -eq 'day') { (Get-Date).Date.AddDays(1 - $Days).ToUniversalTime() } else { [datetime]::UtcNow.AddDays(-$Days) }
$records = foreach ($file in $files) {
    $number = 0
    foreach ($line in Get-Content -LiteralPath $file) {
        $number++
        try {
            $record = $line | ConvertFrom-Json
            $time = ([datetime]$record.time).ToUniversalTime()
        }
        catch {
            Write-Warning "Skipped $(Split-Path $file -Leaf) line ${number}: not a usage record."
            continue
        }
        if ($time -lt $since) { continue }
        $group = switch ($By) {
            'day' { $time.ToLocalTime().ToString('yyyy-MM-dd') }
            default { if ($null -eq $record.$By) { '(none)' } else { $record.$By } }
        }
        $record | Add-Member -NotePropertyName group -NotePropertyValue $group -PassThru
    }
}

# The middle value, or the mean of the middle two; null when no record has one.
function Get-Median($Values) {
    $sorted = @($Values | Where-Object { $null -ne $_ } | Sort-Object)
    if ($sorted.Count -eq 0) { return $null }   # not -not: @(0) is false
    ($sorted[[math]::Floor(($sorted.Count - 1) / 2)] + $sorted[[math]::Floor($sorted.Count / 2)]) / 2
}

$rows = $records | Group-Object group | Sort-Object Name | ForEach-Object {
    $set = $_.Group
    [pscustomobject][ordered]@{
        $By               = $_.Name
        requests          = $set.Count
        errors            = @($set | Where-Object { "$($_.status)" -ne '200' }).Count
        prompt_tokens     = [long]($set | Measure-Object prompt_tokens -Sum).Sum
        completion_tokens = [long]($set | Measure-Object completion_tokens -Sum).Sum
        no_usage          = @($set | Where-Object { $null -eq $_.prompt_tokens -or $null -eq $_.completion_tokens }).Count
        median_wait_s     = Get-Median $set.wait_s
        median_decode_tps = Get-Median $set.decode_tps
    }
}

if ($PassThru) { $rows } else { $rows | Format-Table -AutoSize }
