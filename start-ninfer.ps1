# Starts ninfer at 127.0.0.1:8412, after stopping Strata and the router. Ready in 8-15 s.
#   .\start-ninfer.ps1                             Qwen3.8-27B on GPU 1 (ninfer-3090 v0.18.0, run.bat's qwen38-27b profile)
#   .\start-ninfer.ps1 -Model inkling2-mini-swift  Swift Inkling 2 Mini IQ4_XS (ninfer-all, thinks less) on GPU 1, 256K context
#   .\start-ninfer.ps1 -Model inkling2-mini-q8     Inkling 2 Mini UD-Q8_K_XL on both GPUs, 512K context
#   .\start-ninfer.ps1 -Model <name>               another v0.18.0 run.bat model; its .ninfer file must be in F:\AI\ninfer-3090\models
# Every Inkling profile has JSON mode, and images unless it says Vision = $false. Its model id is the profile name
# with dashes (inkling-2-mini-q8).
# The router must be stopped, not just unloaded: any client request would load a two-GPU preset beside ninfer.
# See README § ninfer-3090 and § Inkling 2 Mini.
param([string]$Model = 'qwen38-27b')
$ErrorActionPreference = 'Stop'

$NinferDir = 'F:\AI\ninfer-3090'
$Build     = 'ninfer-rtx3090-windows-x64-0.18.0-rtx3090'
# ninfer-all continues the ninfer-3090 line and is the only build with Inkling 2; its run.bat has no profile for it.
$InklingBuild = 'ninfer-windows-x64-cuda12.9-sm70-75-80-86-89-1df7897c45a6'
# ukisai's fine-tune, converted here from its GGUF with the base model's drafters (README § Swift Inkling 2 Mini).
$SwiftIQ4XS = 'models\swift-inkling2-iq4xs\Swift-Inkling-2-Mini-IQ4_XS-ninfer-v3.ninfer'
# The 2026-11-24 artifact carries the mainline DSpark drafter and incoai's DFlash2.
$Q8KXL = 'models\inkling2-q8kxl-20261124\Inkling-2-Mini-UD-Q8_K_XL-ninfer-v3.ninfer'
# The KV cache (MXFP8 by default, ~22 KiB a token on 2026-11-25.3) stays whole on the first device, so context is bounded by GPU 1.
# Two GPUs divide only the routed experts (--tensor-parallel); the split puts most of them on GPU 0 to leave GPU 1
# room for the cache. Measured 2026-11-23 (README § Inkling 2 Mini), GPU 1 / GPU 0 with the desktop: q8 21.8 / 15.6 GiB;
# on the 2026-11-25.3 build 21,790 / 17,242 MiB (README § ninfer-all 2026-11-25.3).
$TwoGpus = '--devices 1,0 --tensor-parallel'
$Inkling = @{
    'inkling2-mini-swift' = @{ File = $SwiftIQ4XS; Context = 262144; Gpus = ''; Effort = 'max' }   # trained for max
    'inkling2-mini-q8'   = @{ File = $Q8KXL; Context = 524288; Gpus = "$TwoGpus --tensor-split 1,3" }
}
$LogDir = Join-Path $PSScriptRoot 'logs'
$Log    = Join-Path $LogDir 'ninfer.log'

$VisibleGpus = '1'
if ($Inkling.ContainsKey($Model)) {
    $Spec = $Inkling[$Model]
    $Server = Join-Path $NinferDir "$InklingBuild\ninfer-serve.exe"
    $Artifact = Join-Path $NinferDir $Spec.File
    foreach ($path in $Server, $Artifact) { if (-not (Test-Path $path)) { throw "$path not found." } }
    if ($Spec.Gpus) {
        . (Join-Path $PSScriptRoot 'tray-settings.ps1')
        if (Get-TraySetting 'ReserveGpu0') { throw 'GPU 0 is reserved for ComfyUI (tray: Reserve GPU 0). This profile uses both GPUs; untick it first.' }
        $VisibleGpus = '0,1'   # ninfer's device 1 is then GPU 1 under PCI_BUS_ID order
    }
    # The host cache holds one pinned image per retained conversation (~6 GiB at 379k tokens); the 8 GiB default likely
    # evicted long ones (README § Inkling's context cache). --prefix-cache-file saves it when the server stops through
    # POST /shutdown, which stop-ninfer.ps1 sends with this admin token, and restores it at the next start of the same
    # profile.
    $CacheFile = Join-Path $NinferDir "cache\$Model.pfx"
    $TokenFile = Join-Path $LogDir 'ninfer-admin-token'
    New-Item -ItemType Directory -Force (Split-Path $CacheFile), $LogDir | Out-Null
    if (-not (Test-Path $TokenFile)) { [guid]::NewGuid().ToString('N') | Set-Content -NoNewline $TokenFile }
    $Vision = if ($Spec.Vision -eq $false) { '' } else { '--vision' }
    # --default-reasoning-effort: what a request that names no effort gets, so a client's "default" is known: high
    # (the template's own default) unless the profile sets Effort (README § opencode).
    $Effort = $Spec.Effort ?? 'high'
    $Command = "`"$Server`" `"$Artifact`" --model-id $($Model -replace '^inkling2', 'inkling-2')" +
        " --host 127.0.0.1 --port 8412 --max-context $($Spec.Context) $Vision --structured-output $($Spec.Gpus)" +
        " --default-reasoning-effort $Effort --host-cache-mib 20480 --prefix-cache-file `"$CacheFile`" --admin-token $(Get-Content -Raw $TokenFile)"
} else {
    $RunScript = Join-Path $NinferDir "$Build\run.bat"
    if (-not (Test-Path $RunScript)) { throw "$RunScript not found." }
    # run.bat exits with "Unknown model" only after the router is stopped below, leaving nothing running.
    if (-not (Select-String -Path $RunScript -SimpleMatch "if /i `"%MODEL_KEY%`"==`"$Model`"" -Quiet)) {
        throw "Unknown model '$Model'. Inkling profiles: $(($Inkling.Keys | Sort-Object) -join ', '); run.bat models: see $RunScript."
    }
    $Command = "`"$RunScript`" $Model"
}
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
if (Test-Path $Log) { Move-Item -Force $Log (Join-Path $LogDir 'ninfer.prev.log') }

# stdin from nul: run.bat or ninfer-serve must never wait on a prompt while it runs hidden.
cmd /c "$Command < nul 2>&1" | Tee-Object -FilePath $Log
