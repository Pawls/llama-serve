# Regenerates the llama-router, strata, ninfer and llama-serve (front door :8409) providers in opencode's config from the files that define them,
# so the model list, context sizes and image/reasoning flags never drift from the servers. Keeps every other key of
# the file (mcp, ...) and keeps a router or Strata model's display name when the file already has one for that id
# (ninfer names carry the file and context, and a Strata id that sizes share names them, so those are always regenerated).
#   .\sync-opencode.ps1            write ~\.config\opencode\opencode.jsonc (opencode reloads it by itself)
#   .\sync-opencode.ps1 -WhatIf    print what would change, write nothing
#   .\sync-opencode.ps1 -StrataSize <size>   as if that Strata size were the one last started (default: logs\strata-size)
# Sources: presets.ini (router: model, ctx-size, mmproj, reasoning, chat-template-kwargs), F:\AI\strata\terminal\strata-*.json
# (Strata: model_name, --max-context, --batch or --slots) and ninfer-profiles.json (ninfer: context, GPUs, file). Output limits are the
# -OutputLimits and -FileOutputLimits defaults below.
# Run it after editing any of those. Strata's and ninfer's start-up scripts stay the owners of those values.
# "default" in the effort picker sends no effort: each server pins what it answers then (README § Using the front door).
[CmdletBinding(SupportsShouldProcess)]
param(
    [string]$Config = (Join-Path $HOME '.config\opencode\opencode.jsonc'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    [string]$Presets = (Join-Path $PSScriptRoot 'presets.ini'),
    [string]$NinferProfiles = (Join-Path $PSScriptRoot 'ninfer-profiles.json'),
    # The settings saved over the launch files' (README § Changing a model's settings).
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    # The Strata size last started, with the context it runs with when known: '<size> <tokens>' (sync-strata-size.ps1 records it). An id that sizes share
    # takes this size's context, pictures and slots on :8411; '' or a size of another id leaves the largest context.
    [string]$StrataSize = (& { $record = Join-Path $PSScriptRoot 'logs\strata-size'; if (Test-Path $record) { (Get-Content $record -Raw).Trim() } }),
    # Catalog providers opencode would otherwise connect from environment variables (models.dev ids).
    [string[]]$DisableProviders = @('cloudflare-ai-gateway', 'cloudflare-workers-ai', 'huggingface'),
    # Strata model id -> limit.output, the max_tokens opencode sends (thinking and answer together); without one opencode
    # sends 32,000 and Strata keeps a quarter for the answer, so thinking stops at 24,000. opencode caps it at 256,000.
    # Qwen4: its model card's 262,144 reasoning + 131,072 answer (README § Using the front door, "How long a reply may run").
    [hashtable]$OutputLimits = @{ 'qwen4-35b-a3b-ud-q4_k_xl' = 393216 },
    # Model file name pattern -> limit.output for router presets and ninfer profiles. Qwen3.8-27B and its tunes: the model
    # card's 262,144 reasoning + 131,072 answer; with 32,000 an xhigh first reply ran out while still thinking.
    # Muse Glimmer 1.5: our choice, above the 65,536 tokens its hardest coding tasks ran into (README § Muse Glimmer 1.5).
    [hashtable]$FileOutputLimits = @{ 'Qwen3[._]8[-_]27B' = 393216; 'Muse-Glimmer-1[.]5' = 131072 }
)
$ErrorActionPreference = 'Stop'

$existing = if (Test-Path $Config) { Get-Content $Config -Raw | ConvertFrom-Json -AsHashtable } else { @{} }
$oldProviders = if ($existing.providers) { $existing.providers } else { @{} }

function Get-OldName([string]$Provider, [string]$Id) {
    $old = $oldProviders[$Provider]
    if ($old -and $old.models -and $old.models[$Id]) { return $old.models[$Id].name }
}

# opencode writes the compaction summary in the background, which on a one-slot server blocks the live turn. It has no
# per-model switch, but skips the summary once the last reply is older than the model's cache ttl less 30 s, so a 1 s
# ttl turns it off for that model alone (README § Using the front door).
# ninfer rejects any ttl but 30m ("prompt_cache_options.ttl must be '30m'"), so its models pass -Ttl 30m and keep
# opencode's background compaction.
function New-Model([string]$Name, [int]$Context, [bool]$Image, $Effort, $Output, [switch]$Background, [string]$Ttl = '1s') {
    $caps = [ordered]@{ tools = $true; input = @(if ($Image) { 'text', 'image' } else { 'text' }); output = @('text') }
    if ($Effort) { $caps.reasoning = $Effort }
    $limit = [ordered]@{ context = $Context }
    if ($Output) { $limit.output = $Output }
    $model = [ordered]@{ name = $Name; capabilities = $caps; limit = $limit }
    # warming reads the same ttl as its keep-alive interval, so it stays off wherever the ttl is this short.
    if (-not $Background) { $model.settings = @{ cache = [ordered]@{ ttl = $Ttl; warming = $false } } }
    $model
}

$usedPatterns = @{}
function Get-FileOutputLimit([string]$File) {
    foreach ($pattern in $FileOutputLimits.Keys) {
        if ([IO.Path]::GetFileName($File) -match $pattern) {
            $usedPatterns[$pattern] = $true
            return $FileOutputLimits[$pattern]
        }
    }
}

. (Join-Path $PSScriptRoot 'model-sources.ps1')

$StrataSize, $runningContext = $StrataSize -split ' '

# Router: one model per preset section.
$router = [ordered]@{}
$routerPresets = Get-RouterModels $Presets
foreach ($id in $routerPresets.Keys) {
    $p = $routerPresets[$id]
    Set-LoadSettings 'router' $p (Get-SavedSettings 'router' $id $p $Saved)
    $levels = Get-RouterEfforts $p
    $effort = if ($levels) { [ordered]@{ supported = $true; effort = $levels } }
    $fallback = ($id -replace '-', ' ') + ' (router)'
    $name = (Get-OldName 'llama-router' $id) ?? $fallback
    $router[$id] = New-Model $name (Get-RouterContext $p) ([bool]$p['mmproj']) $effort (Get-FileOutputLimit $p['model'])
}

# Strata: one entry per model id; :8411 serves the loaded size (AGENTS.md § Strata). Sizes that share an id (Qwen4's)
# cannot be told apart on :8411, so that entry's name gives every size and is always regenerated.
$strata = [ordered]@{}
# xhigh is Qwen4's top level (its high is one below); on Flash-Next Strata sends high and xhigh alike as xhigh.
$strataEffort = [ordered]@{ supported = $true; effort = @('low', 'medium', 'high', 'xhigh'); toggle = $true }
# A kept name must not be one generated for a shared id: it would outlive the size a removal took away.
$sharedName = '\(Strata: .+, whichever runs\)$'
$strataById = [ordered]@{}   # model id -> its sizes, in file-name order
foreach ($s in Get-StrataConfigs $StrataDir $Saved) {
    if (-not $strataById.Contains($s.ModelName)) { $strataById[$s.ModelName] = [Collections.Generic.List[object]]::new() }
    $strataById[$s.ModelName].Add($s)
}
foreach ($id in $strataById.Keys) {
    $sizes = $strataById[$id]
    $oldName = Get-OldName 'strata' $id
    $name = if ($sizes.Count -gt 1) { "$id (Strata: $($sizes.Size -join ' or '), whichever runs)" }
            elseif ($oldName -and $oldName -notmatch $sharedName) { $oldName }
            else { "$id (Strata)" }
    # On :8411 the id cannot say which size runs. The size last started does: opencode reloads this file when it
    # changes (README § Using the front door, "Equal ids"). Without one, the largest context keeps a 1M size whole (on a smaller size the
    # server's overflow error makes opencode compact) and one one-slot size turns background compaction off.
    $started = @($sizes | Where-Object Size -eq $StrataSize)
    if ($started) { $sizes = $started }
    $context = if ($started -and $runningContext) { [int]$runningContext } else { ($sizes.Context | Measure-Object -Maximum).Maximum }
    $strata[$id] = New-Model $name $context (-not ($sizes.Vision -contains $false)) $strataEffort $OutputLimits[$id] -Background:(($sizes.Slots | Measure-Object -Minimum).Minimum -gt 1)
}
foreach ($id in $OutputLimits.Keys) {
    if (-not $strataById.Contains($id)) { Write-Warning "-OutputLimits names $id, which no Strata config serves: its limit is not written." }
}

# ninfer: every profile.
$ninfer = [ordered]@{}
$ninferEffort = [ordered]@{ supported = $true; effort = @('minimal', 'low', 'medium', 'high', 'xhigh', 'max'); toggle = $true }
foreach ($n in Get-NinferProfiles $NinferProfiles $Saved) {
    $gpus = if ($n.Gpu1) { 'GPU 1' } else { '2 GPUs' }
    $name = "$($n.Name) (ninfer, $gpus, $($n.Context / 1024)K)"
    $ninfer[$n.Id] = New-Model $name $n.Context $n.Vision $ninferEffort (Get-FileOutputLimit $n.File) -Ttl '30m'
}
foreach ($pattern in $FileOutputLimits.Keys) {
    if (-not $usedPatterns.Contains($pattern)) { Write-Warning "-FileOutputLimits pattern $pattern matches no router preset or ninfer profile: its limit is not written." }
}

# Front door: every id of the three engines on one port, named as the tray's SwitchTarget.Add names them. An id an
# earlier engine already lists is <engine>/<id>, when two engines report the same id (README § Using the front door,
# "Equal ids"). A Strata id that sizes share is listed only
# as strata/<size> per size, the names that always start that size; the bare id follows whichever runs.
$door = [ordered]@{}
function Add-DoorModel([string]$Engine, [string]$Id, $Model) {
    $door[$(if ($door.Contains($Id)) { "$Engine/$Id" } else { $Id })] = $Model
}
function New-DoorModel($Model) {
    New-Model ($Model.name -replace '\)$', ', front door)') $Model.limit.context ($Model.capabilities.input -contains 'image') $Model.capabilities.reasoning $Model.limit.output -Background:(-not $Model.Contains('settings')) -Ttl $(if ($Model.Contains('settings')) { $Model.settings.cache.ttl } else { '1s' })
}
foreach ($id in $router.Keys) { Add-DoorModel 'router' $id (New-DoorModel $router[$id]) }
foreach ($id in $strata.Keys) {
    if ($strataById[$id].Count -eq 1) { Add-DoorModel 'strata' $id (New-DoorModel $strata[$id]); continue }
    foreach ($s in $strataById[$id]) {
        $name = if ($s.Slots -gt 1) { "$($s.Size), $($s.Slots) slots" } else { $s.Size }
        $door["strata/$($s.Size)"] = New-Model "$name (Strata, front door)" $s.Context $s.Vision $strataEffort $OutputLimits[$id] -Background:($s.Slots -gt 1)
    }
}
foreach ($id in $ninfer.Keys) { Add-DoorModel 'ninfer' $id (New-DoorModel $ninfer[$id]) }
$tokenFile = (Join-Path $PSScriptRoot 'logs\switchboard-token') -replace '\\', '/'

$engine = '@opencode/ai/providers/openai-compatible'
$existing.providers = [ordered]@{
    'llama-router' = [ordered]@{ name = 'llama-serve router (llama.cpp, :8410)'; package = $engine
        settings = @{ baseURL = 'http://127.0.0.1:8410/v1' }; models = $router }
    strata = [ordered]@{ name = 'Strata (Qwen3.8-Flash-Next, :8411)'; package = $engine
        settings = @{ baseURL = 'http://127.0.0.1:8411/v1' }; models = $strata }
    ninfer = [ordered]@{ name = 'ninfer (Inkling 2 Mini, :8412)'; package = $engine
        settings = @{ baseURL = 'http://127.0.0.1:8412/v1' }; models = $ninfer }
    # The token is read from its file when opencode loads the config, so it never lands in this file.
    'llama-serve' = [ordered]@{ name = 'llama-serve front door (all engines, :8409)'; package = $engine
        settings = @{ baseURL = 'http://127.0.0.1:8409/v1' }
        headers = [ordered]@{ Authorization = "Bearer {file:$tokenFile}" }; models = $door }
}
$existing.disabled_providers = $DisableProviders
# The global switch would also turn off the multi-slot sizes' background compaction.
if ($existing.compaction) {
    $existing.compaction.Remove('background')
    if (-not $existing.compaction.Count) { $existing.Remove('compaction') }
}
$header = "// Generated by F:\AI\llama-serve\sync-opencode.ps1 (providers only; other keys are kept). Edit the sources, then rerun it.`n" +
    "// The llama-serve provider (:8409) needs the tray's front door on and starts whichever engine serves the model.`n" +
    "// Router autostarts; Strata (:8411) and ninfer (:8412) start from the tray and only one engine holds the GPUs.`n"
$json = $header + ($existing | ConvertTo-Json -Depth 12)

if ($PSCmdlet.ShouldProcess($Config, "write $($router.Count) router, $($strata.Count) Strata, $($ninfer.Count) ninfer, $($door.Count) front-door models")) {
    . (Join-Path $PSScriptRoot 'replace-file.ps1')
    # opencode reloads this file on every write (README § Using the front door, "Equal ids").
    if (-not (Set-FileText $Config ($json + [Environment]::NewLine))) { return }
    "Wrote $Config ($($router.Count) router, $($strata.Count) Strata, $($ninfer.Count) ninfer, $($door.Count) front-door models)"
}
