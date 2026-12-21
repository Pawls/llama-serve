# Tells the clients that keep one entry per Strata model id which size :8411 is about to serve, so an id that sizes
# share (Qwen4's: 1M alone, or 3 slots of 262K or 384K) carries the running size's context instead of the largest.
#   .\sync-strata-size.ps1 -Size <size> [-Context <tokens>]    <size> as start-strata.ps1 -Model takes it; the context
#                                        this start runs with when its settings were changed
# start-strata.ps1 runs it before every launch. It
#   - records the size, and the context given, in logs\strata-size, which sync-opencode.ps1 reads on any later run;
#   - regenerates opencode's config (sync-opencode.ps1), which opencode reloads by itself;
#   - sets maxInputTokens on VS Code's entry (context less the entry's maxOutputTokens); VS Code
#     watches that file. Only that number changes: the entry is hand-written (AGENTS.md, clients).
# Pi needs none of this: its extension reads Strata's /health (clients\pi\strata-context.ts). README § Using the front
# door, "Equal ids", has the reasoning.
param(
    [Parameter(Mandatory)][string]$Size,
    [int]$Context,
    [string]$Record = (Join-Path $PSScriptRoot 'logs\strata-size'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    [string]$OpencodeConfig = (Join-Path $HOME '.config\opencode\opencode.jsonc'),
    [string]$VsCodeModels = (Join-Path $env:APPDATA 'Code\User\chatLanguageModels.json')
)
$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force (Split-Path $Record) | Out-Null
$running = if ($Context) { "$Size $Context" } else { $Size }
Set-Content -Path $Record -Value $running -Encoding utf8NoBOM
if (Test-Path $OpencodeConfig) {
    # One client's file failing must not keep the other on the previous size.
    try { & (Join-Path $PSScriptRoot 'sync-opencode.ps1') -Config $OpencodeConfig -StrataDir $StrataDir -StrataSize $running }
    catch { Write-Warning "opencode's config was not updated: $_" }
}

if (-not (Test-Path $VsCodeModels)) { return }
. (Join-Path $PSScriptRoot 'model-sources.ps1')
$started = Get-StrataConfigs $StrataDir | Where-Object Size -eq $Size
if (-not $started) { return }
if (-not $Context) { $Context = $started.Context }
. (Join-Path $PSScriptRoot 'client-context.ps1')
if (Set-VsCodeContext $VsCodeModels $started.ModelName 8411 $Context) {
    "Set $($started.ModelName) to the context of $Size in $VsCodeModels"
}
