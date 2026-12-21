# Starts Strata (Qwen3.8-Flash-Next) on 127.0.0.1:8411 after freeing the GPUs from ninfer and the router's model.
# -Settings <file>: this start's changed settings instead of the saved ones (README § Changing a model's settings).
# Strata's own flags live in the run-<model>.bat its setup wrote; this script only picks and launches it.
param([string]$Model = 'swift-iq3_s', [string]$Settings)
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot 'strata-dir.ps1')
$SizeScript = Join-Path $StrataDir "run-$Model.bat"
$ConfigPath = Join-Path $StrataDir "strata-$Model.json"
$LogDir     = Join-Path $PSScriptRoot 'logs'
$Log        = Join-Path $LogDir 'strata.log'

foreach ($file in $SizeScript, $ConfigPath) {
    if (-not (Test-Path $file)) { throw "$file not found. Install the model with F:\AI\strata\START-HERE.bat first." }
}
$strataConfig = Get-Content $ConfigPath -Raw | ConvertFrom-Json

. (Join-Path $PSScriptRoot 'tray-settings.ps1')
. (Join-Path $PSScriptRoot 'model-sources.ps1')
if ((Get-TraySetting 'ReserveGpu0') -and -not (Test-StrataGpu1 $strataConfig)) {
    throw 'GPU 0 is reserved for ComfyUI (tray: Reserve GPU 0). This model uses both GPUs; untick it first.'
}

$builtIn = Get-Content $ConfigPath -Raw | ConvertFrom-Json -AsHashtable
$changes = Get-ActiveSettings 'strata' $Model $builtIn (Join-Path $PSScriptRoot 'load-settings.saved.json') $Settings
$context = if ($changes.Contains('--max-context')) { $changes['--max-context'] } else { Get-FlagValue $builtIn.args '--max-context' }

# Sizes that share a model id differ in context, and a changed setting can change it; a client file that cannot be written must not stop the start.
try { & (Join-Path $PSScriptRoot 'sync-strata-size.ps1') -Size $Model -Context $context | Out-Null }
catch { Write-Warning "Clients keep the previous Strata size's limits: $_" }

# Strata fills both cards' VRAM with its expert caches; a router model or ninfer beside it fails or slows both.
& (Join-Path $PSScriptRoot 'stop-ninfer.ps1')
& (Join-Path $PSScriptRoot 'unload-router-model.ps1')

$IdleMinutes = Get-TraySetting 'StrataIdleMinutes'
if ($null -ne $IdleMinutes) {
    # Strata reads idle_unload_s from its config at start; a missing key means it never unloads.
    $wanted = $IdleMinutes * 60
    if ($strataConfig.idle_unload_s -ne $wanted -and ($wanted -gt 0 -or $strataConfig.idle_unload_s)) {
        Copy-Item $ConfigPath "$ConfigPath.bak" -Force
        $strataConfig.PSObject.Properties.Remove('idle_unload_s')
        if ($wanted -gt 0) { $strataConfig | Add-Member -NotePropertyName idle_unload_s -NotePropertyValue $wanted }
        $strataConfig | ConvertTo-Json -Depth 20 | Set-Content $ConfigPath
    }
}

# Written after the idle time, so a generated config has it too.
$RunScript = New-StrataRun -Size $Model -StrataDir $StrataDir -OutDir (Join-Path $LogDir 'strata-run') -Settings $changes
Write-RunningRecord (Join-Path $LogDir 'running-strata.json') $(if ($Settings) { $Model }) @{ $Model = $changes }

# Returns the file this run logs to. The previous run's launcher can still hold the log (its Tee-Object shares it
# for reading only, so neither a move nor an append works): wait for it, then log beside it rather than not start.
function Resolve-StrataLog([string]$log, [int]$waitSeconds = 30) {
    if (-not (Test-Path $log)) { return $log }
    $previous = Join-Path (Split-Path $log) 'strata.prev.log'
    $deadline = (Get-Date).AddSeconds($waitSeconds)
    while ($true) {
        try { Move-Item -Force $log $previous; return $log }
        catch { if ((Get-Date) -ge $deadline) { break }; Start-Sleep -Milliseconds 500 }
    }
    $instead = Join-Path (Split-Path $log) ("strata.{0:yyyyMMdd-HHmmss}.log" -f (Get-Date))
    Write-Warning "$log is still in use after $waitSeconds s; logging to $instead."
    $instead
}

New-Item -ItemType Directory -Force $LogDir | Out-Null
$RunLog = Resolve-StrataLog $Log

# The run script ends with "if errorlevel 1 pause"; stdin from nul lets that return instead of hanging hidden.
cmd /c "`"$RunScript`" < nul 2>&1" | Tee-Object -FilePath $RunLog
