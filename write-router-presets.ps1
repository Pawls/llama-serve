# Writes logs\presets.run.ini, the preset file the router runs on: presets.ini with the tray's idle time and Reserve GPU 0
# (tray-settings.json), the saved settings (load-settings.saved.json) and one load's settings applied. presets.ini itself
# is never written. A running router picks the file up on GET /models?reload=1, which unloads a loaded model whose
# section changed. Also writes logs\running-router.json: which presets have changed settings, for the tray.
#   .\write-router-presets.ps1                    with the saved settings
#   .\write-router-presets.ps1 -Settings <file>   one preset with that file's settings instead of its saved ones
param(
    [string]$Settings,
    [string]$Presets = (Join-Path $PSScriptRoot 'presets.ini'),
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    [string]$Out = (Join-Path $PSScriptRoot 'logs\presets.run.ini'),
    [string]$Record = (Join-Path $PSScriptRoot 'logs\running-router.json'),
    [int]$IdleMinutes = (& { . (Join-Path $PSScriptRoot 'tray-settings.ps1'); [int](Get-TraySetting 'RouterIdleMinutes') }),
    [bool]$ReserveGpu0 = (& { . (Join-Path $PSScriptRoot 'tray-settings.ps1'); [bool](Get-TraySetting 'ReserveGpu0') })
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'model-sources.ps1')
. (Join-Path $PSScriptRoot 'replace-file.ps1')

# The section with each changed key set once: in place where it stands, else on a line below the header.
function Set-SectionKeys([string]$Section, $Before, $After) {
    foreach ($key in $After.Keys | Where-Object { $Before[$_] -cne $After[$_] } | Sort-Object) {
        $line = [regex]::new("(?m)^$([regex]::Escape($key))\s*=[^\r\n]*")
        $new = "$key = $($After[$key])"
        $Section = if ($line.IsMatch($Section)) { $line.Replace($Section, { $new }) }
                   else { [regex]::new('(?m)^\[[^\r\n]+').Replace($Section, { "$($args[0].Value)`n$new" }, 1) }
    }
    $Section
}

$text = [IO.File]::ReadAllText($Presets)
$models = Get-RouterModels $Presets
$onceId = if ($Settings) { (Get-Content -LiteralPath $Settings -Raw | ConvertFrom-Json).id }
if ($onceId -and -not $models.Contains($onceId)) { throw "presets.ini has no [$onceId]." }

$changes = [ordered]@{}
foreach ($id in $models.Keys) {
    $set = Get-ActiveSettings 'router' $id $models[$id] $Saved $(if ($id -ceq $onceId) { $Settings })
    if ($set.Count) { $changes[$id] = $set }
}
$sections = $text -split '(?m)^(?=\[)'
if ($ReserveGpu0) {
    # A preset passes only if it sets `device` and every device/spec-draft-device line is CUDA1.
    $onlyCuda1 = {
        param($section)
        $devices = [regex]::Matches($section, '(?m)^(?:spec-draft-)?device\s*=\s*(\S.*?)\s*$') | ForEach-Object { $_.Groups[1].Value }
        ($section -match '(?m)^device\s*=') -and -not ($devices | Where-Object { $_ -ne 'CUDA1' })
    }
    $sections = $sections | Where-Object { $_ -match '^\[\*\]' -or (& $onlyCuda1 $_) }
}
$sections = foreach ($section in $sections) {
    $id = if ($section -match '^\[(.+)\]\s*(\r?\n|$)') { $Matches[1] }
    if (-not $id -or -not $changes.Contains($id)) { $section; continue }
    $after = $models[$id].Clone()
    Set-LoadSettings 'router' $after $changes[$id]
    Set-SectionKeys $section $models[$id] $after
}
$text = $sections -join ''
if ($IdleMinutes -gt 0) { $text = $text -replace '(?m)^\[\*\]\r?$', "[*]`nsleep-idle-seconds = $($IdleMinutes * 60)" }

New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
$null = Set-FileText $Out $text
Write-RunningRecord $Record $onceId $changes
$Out
