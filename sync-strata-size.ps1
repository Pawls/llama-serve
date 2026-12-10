# Tells the clients that keep one entry per Strata model id which size :8411 is about to serve, so an id that sizes
# share (Qwen4's: 1M alone, or 3 slots of 262K) carries the running size's context instead of the largest.
#   .\sync-strata-size.ps1 -Size <size>    <size> as start-strata.ps1 -Model takes it
# start-strata.ps1 runs it before every launch. It records the size in logs\strata-size, which sync-opencode.ps1
# reads on any later run, and regenerates opencode's config; opencode reloads that file by itself (README § opencode).
# Pi needs none of this: its extension reads Strata's /health (clients\pi\strata-context.ts).
param(
    [Parameter(Mandatory)][string]$Size,
    [string]$Record = (Join-Path $PSScriptRoot 'logs\strata-size'),
    [string]$OpencodeConfig = (Join-Path $HOME '.config\opencode\opencode.jsonc')
)
$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force (Split-Path $Record) | Out-Null
Set-Content -Path $Record -Value $Size -Encoding utf8NoBOM
if (Test-Path $OpencodeConfig) {
    & (Join-Path $PSScriptRoot 'sync-opencode.ps1') -Config $OpencodeConfig -StrataSize $Size
}
