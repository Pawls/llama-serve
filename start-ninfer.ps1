# Starts ninfer at 127.0.0.1:8412, after stopping Strata and the router. Ready in 8-15 s.
#   .\start-ninfer.ps1                  the first profile in ninfer-profiles.json (Swift Inkling 2 Mini on GPU 1)
#   .\start-ninfer.ps1 -Model <profile> a profile of ninfer-profiles.json, e.g. inkling2-mini-swift
#   .\start-ninfer.ps1 -Build <folder>  another ninfer-all build folder under F:\AI\ninfer-3090, for an upgrade A/B
#   .\start-ninfer.ps1 -Settings <file> this start's changed settings instead of the saved ones (README § Changing a
#                                       model's settings); it leaves the profile's context cache file alone
#   .\start-ninfer.ps1 -WhatIf          print the command line (for cmd /c) and start nothing; GPU 0's reservation is
#                                       not checked
# ninfer-profiles.json holds each profile's model id, file, context, GPUs, images, effort and other flags. Every
# ninfer-all profile has JSON mode, and images unless its row says "vision": false.
# The router must be stopped, not just unloaded: any client request would load a two-GPU preset beside ninfer.
# See README § ninfer-3090 and § Inkling 2 Mini.
param([string]$Model, [string]$Build, [switch]$WhatIf, [string]$Settings,
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    [string]$ProfilesFile = (Join-Path $PSScriptRoot 'ninfer-profiles.json'))
$ErrorActionPreference = 'Stop'

$NinferDir = 'F:\AI\ninfer-3090'
# ninfer-all continues the ninfer-3090 line and is the only build with Inkling 2; every "build": "all" profile runs on it.
$InklingBuild = 'ninfer-windows-x64-cuda12.9-sm60-61-70-75-80-86-89-ceb26c31db78'
if ($Build) { $InklingBuild = $Build }
# The KV cache (format from the profile's --kv-dtype, else MXFP8; README § The rk8v4 cache) stays whole on the first device,
# so context is bounded by GPU 1.
# Two GPUs divide only the routed experts (--tensor-parallel); the split puts most of them on GPU 0 to leave GPU 1
# room for the cache. No installed profile does. Measured 2026-11-23 (README § Inkling 2 Mini), GPU 1 / GPU 0 with the desktop: q8 21.8 / 15.6 GiB;
# on the 2026-11-25.3 build 21,790 / 17,242 MiB (README § ninfer-all 2026-11-25.3).
$Profiles = (Get-Content $ProfilesFile -Raw | ConvertFrom-Json -AsHashtable).profiles
if (-not $Model) { $Model = @($Profiles.Keys)[0] }
$LogDir = Join-Path $PSScriptRoot 'logs'
$Log    = Join-Path $LogDir 'ninfer.log'

$VisibleGpus = '1'
$Spec = $Profiles[$Model]
if ($Spec) {
    . (Join-Path $PSScriptRoot 'model-sources.ps1')
    $Changes = Get-ActiveSettings 'ninfer' $Model $Spec $Saved $Settings
    Set-LoadSettings 'ninfer' $Spec $Changes
}
if ($Spec -and $Spec.build -eq 'all') {
    $ServerDir = Join-Path $NinferDir $InklingBuild
    $Server = Join-Path $ServerDir 'ninfer-serve.exe'
    $Artifact = Join-Path $NinferDir $Spec.file
    foreach ($path in $Server, $Artifact) { if (-not (Test-Path $path)) { throw "$path not found." } }
    if ($Spec.gpus) {
        . (Join-Path $PSScriptRoot 'tray-settings.ps1')
        if (-not $WhatIf -and (Get-TraySetting 'ReserveGpu0')) { throw 'GPU 0 is reserved for ComfyUI (tray: Reserve GPU 0). This profile uses both GPUs; untick it first.' }
        $VisibleGpus = '0,1'   # ninfer's device 1 is then GPU 1 under PCI_BUS_ID order
    }
    # --prefix-cache-file saves the host context cache when the server stops through POST /shutdown, which
    # stop-ninfer.ps1 sends with this admin token, and restores it at the next start of the same profile
    # (README § Inkling's context cache). A -Build start skips it: a .pfx restores only on the build that wrote it,
    # so an A/B would discard the installed build's warm cache. So does a -Settings start, whose cache format can differ.
    $CacheFile = Join-Path $NinferDir "cache\$Model.pfx"
    $CacheArg = if (-not $Build -and -not $Settings) { "--prefix-cache-file `"$CacheFile`"" }
    $TokenFile = Join-Path $LogDir 'ninfer-admin-token'
    # A dry run creates nothing and shows no secret.
    $Token = '<admin token>'
    if (-not $WhatIf) {
        New-Item -ItemType Directory -Force (Split-Path $CacheFile), $LogDir | Out-Null
        if (-not (Test-Path $TokenFile)) { [guid]::NewGuid().ToString('N') | Set-Content -NoNewline $TokenFile }
        $Token = Get-Content -Raw $TokenFile
    }
    $Vision = if ($Spec.vision -eq $false) { '' } else { '--vision' }
    # --default-reasoning-effort: what a request that names no effort gets, so a client's "default" is known
    # (README § opencode).
    $Effort = if ($Spec.effort) { "--default-reasoning-effort $($Spec.effort)" }
    # From the build folder: a profile's --config path is relative to it. Command-line flags override a --config
    # file's values wherever they stand (its header says so); the args come first, as measured.
    $Command = "cd /d `"$ServerDir`" && `"$Server`" `"$Artifact`" $($Spec.args) --model-id $($Spec.modelId)" +
        " --host 127.0.0.1 --port 8412 --max-context $($Spec.context) $Vision --structured-output $($Spec.gpus)" +
        " $Effort $CacheArg --admin-token $Token"
} else {
    throw "Unknown profile '$Model'. Profiles: $(@($Profiles.Keys) -join ', ')."
}
if ($WhatIf) { return $Command }
if (Get-Process ninfer-serve -ErrorAction SilentlyContinue) { throw 'ninfer is already running.' }

& (Join-Path $PSScriptRoot 'stop-strata.ps1')
& (Join-Path $PSScriptRoot 'stop-router.ps1')

# These apply to this process and its children only. The default port, 8080, is signal-cli's, and
# NINFER_GRAFTS=off stops the downloader from fetching a private graft through the Hugging Face login.
$env:CUDA_DEVICE_ORDER = 'PCI_BUS_ID'
$env:CUDA_VISIBLE_DEVICES = $VisibleGpus
$env:NINFER_PORT = '8412'
$env:NINFER_GRAFTS = 'off'
$env:NINFER_MODEL_DIR = Join-Path $NinferDir 'models'

New-Item -ItemType Directory -Force $LogDir | Out-Null
Write-RunningRecord (Join-Path $LogDir 'running-ninfer.json') $(if ($Settings) { $Model }) @{ $Model = $Changes }
if (Test-Path $Log) { Move-Item -Force $Log (Join-Path $LogDir 'ninfer.prev.log') }

# stdin from nul: run.bat or ninfer-serve must never wait on a prompt while it runs hidden.
cmd /c "$Command < nul 2>&1" | Tee-Object -FilePath $Log
