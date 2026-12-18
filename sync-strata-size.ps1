# Tells the clients that keep one entry per Strata model id which size :8411 is about to serve, so an id that sizes
# share (Qwen4's: 1M alone, or 3 slots of 262K or 384K) carries the running size's context instead of the largest.
#   .\sync-strata-size.ps1 -Size <size>    <size> as start-strata.ps1 -Model takes it
# start-strata.ps1 runs it before every launch. It
#   - records the size in logs\strata-size, which sync-opencode.ps1 reads on any later run;
#   - regenerates opencode's config (sync-opencode.ps1), which opencode reloads by itself;
#   - sets maxInputTokens on VS Code's entry for a shared id (context less the entry's maxOutputTokens); VS Code
#     watches that file. Only that number changes: the entry is hand-written (AGENTS.md, clients).
# Pi needs none of this: its extension reads Strata's /health (clients\pi\strata-context.ts). README § Using the front
# door, "Equal ids", has the reasoning.
param(
    [Parameter(Mandatory)][string]$Size,
    [string]$Record = (Join-Path $PSScriptRoot 'logs\strata-size'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    [string]$OpencodeConfig = (Join-Path $HOME '.config\opencode\opencode.jsonc'),
    [string]$VsCodeModels = (Join-Path $env:APPDATA 'Code\User\chatLanguageModels.json')
)
$ErrorActionPreference = 'Stop'

New-Item -ItemType Directory -Force (Split-Path $Record) | Out-Null
Set-Content -Path $Record -Value $Size -Encoding utf8NoBOM
if (Test-Path $OpencodeConfig) {
    # One client's file failing must not keep the other on the previous size.
    try { & (Join-Path $PSScriptRoot 'sync-opencode.ps1') -Config $OpencodeConfig -StrataDir $StrataDir -StrataSize $Size }
    catch { Write-Warning "opencode's config was not updated: $_" }
}

if (-not (Test-Path $VsCodeModels)) { return }
. (Join-Path $PSScriptRoot 'model-sources.ps1')
$sizes = @(Get-StrataConfigs $StrataDir)
$started = $sizes | Where-Object Size -eq $Size
# An id only one size has never changes its limit, so its entry stays as written.
if (-not $started -or @($sizes | Where-Object ModelName -eq $started.ModelName).Count -lt 2) { return }

# Reading through a StreamReader finds the file's encoding, so a byte order mark is written back as found.
$reader = [IO.StreamReader]::new($VsCodeModels, [Text.UTF8Encoding]::new($false), $true)
try { $text = $reader.ReadToEnd(); $encoding = $reader.CurrentEncoding } finally { $reader.Dispose() }
$id = [regex]::Escape($started.ModelName)
# A model entry is a brace pair with no braces inside.
$patched = [regex]::Replace($text, '\{[^{}]*\}', {
        param($entry)
        $body = $entry.Value
        if ($body -notmatch """id""\s*:\s*""$id""" -or $body -notmatch '"url"\s*:\s*"[^"]*:8411/' -or
            $body -notmatch '"maxOutputTokens"\s*:\s*(\d+)') { return $body }
        $input_ = $started.Context - [int]$Matches[1]
        $body -replace '("maxInputTokens"\s*:\s*)\d+', "`${1}$input_"
    })
. (Join-Path $PSScriptRoot 'replace-file.ps1')
if (Set-FileText $VsCodeModels $patched $encoding) {
    "Set $($started.ModelName) to the context of $Size in $VsCodeModels"
}
