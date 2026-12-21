# Builds the model finder's catalog (README.md § Using the model finder): one entry per router preset, Strata size and ninfer
# profile, with quant, context, images, GPUs, thinking and drafter read from the launch files (model-sources.ps1), the
# description, family, measured speed, GPU 0 room left for BoxelBuilder (gpu0Free), code-only and no-refusals flags
# from model-catalog.json, and its files on disk
# (model-files.ps1): location, files, bytes (each file once) and freeBytes (files no other entry uses). Beside the
# entries' settings (what a load may change, with the built-in value and the saved one): unused (folders and files under the model roots no entry uses) and caches (each ninfer profile's context
# cache). The tray runs
# it when the catalog is older than a source; run it by hand to see what the page will show.
#   .\model-catalog.ps1                      write logs\model-catalog.json
#   .\model-catalog.ps1 -Out <file>          write elsewhere
# An entry with no model-catalog.json row is still listed and named under "missing"; add its row.
param(
    [string]$Out = (Join-Path $PSScriptRoot 'logs\model-catalog.json'),
    [string]$Presets = (Join-Path $PSScriptRoot 'presets.ini'),
    [string]$NinferScript = (Join-Path $PSScriptRoot 'start-ninfer.ps1'),
    [string]$NinferProfiles = (Join-Path $PSScriptRoot 'ninfer-profiles.json'),
    [string]$Metadata = (Join-Path $PSScriptRoot 'model-catalog.json'),
    # The settings saved over the launch files'; context, images and thinking show them.
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    # Scanned for files no entry uses, with the ninfer folder; a missing root is skipped.
    [string]$ModelsDir = 'F:\AI\models\llm',
    [string]$StrataDataDir = 'F:\AI\Strata-data'
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'model-sources.ps1')
. (Join-Path $PSScriptRoot 'model-files.ps1')

$meta = Get-Content $Metadata -Raw | ConvertFrom-Json -AsHashtable
$missing = [Collections.Generic.List[string]]::new()

# The rows of Get-ModelSettings the page and the tray show, each with its saved value when it has one.
function Get-SettingRows([string]$Engine, [string]$Id, $Model) {
    $changed = Get-SavedSettings $Engine $Id $Model $Saved
    foreach ($row in Get-ModelSettings $Engine $Model) {
        if ($changed.Contains($row.key)) { $row | Add-Member saved $changed[$row.key] }
        $row | Select-Object * -ExcludeProperty field
    }
}

function New-Entry([string]$Id, [string]$Engine, [string]$ModelId, [int]$Context, [bool]$Vision, [bool]$Gpu1,
                   [string]$Thinking, [string]$Drafter, [string[]]$Weights) {
    $row = $meta.entries[$Id]
    if (-not $row) { $missing.Add($Id); $row = @{} }
    $entry = [ordered]@{
        id          = $Id
        engine      = $Engine
        modelId     = $ModelId
        family      = $row.family ?? $Id
        description = $row.description ?? ''
        quant       = Get-QuantName $Weights
        context     = $Context
        vision      = $Vision
        gpus        = if ($Gpu1) { 'gpu1' } else { 'both' }
        # A router preset's reasoning flags win; Strata, ninfer and presets without them take the JSON row's.
        thinking    = if ($Thinking) { $Thinking } else { $row.thinking ?? 'none' }
        drafter     = if ($Drafter) { $Drafter } else { $null }
        codeOnly    = [bool]$row.codeOnly
        noRefusals  = [bool]$row.noRefusals
        speed       = $row.speed
    }
    # What the model leaves free on GPU 0 for BoxelBuilder's gl tier; only rows someone measured carry it.
    if ($row.gpu0Free) {
        $entry.gpu0FreeMiB = [int]$row.gpu0Free.mib
        $entry.gpu0FreeNote = $row.gpu0Free.note
        $entry.gpu0FreeEstimate = [bool]$row.gpu0Free.estimate
    }
    $entry
}

# A budget of 0 turns thinking off whatever reasoning says; -1 is llama-server's default (unlimited), so it says
# nothing. auto thinks when the template can. With no reasoning key the model-catalog.json row decides.
function Get-RouterThinking($Preset) {
    if ($Preset['reasoning-budget'] -eq '0') { return 'off' }
    $reasoning = $Preset['reasoning']
    if ($reasoning -eq 'auto') { return 'on' }
    $reasoning
}

$entries = [Collections.Generic.List[object]]::new()
# Per entry, in the same order: the files it runs (weights first) and those counted only when they exist.
$refs = [Collections.Generic.List[object]]::new()
function Add-Entry($Entry, $Paths, $Extras, $Settings) {
    $Entry.settings = @($Settings)
    $entries.Add($Entry)
    $refs.Add(@{ Paths = @($Paths); Extras = @($Extras | Where-Object { $_ -and (Test-Path -LiteralPath $_) }) })
}
$routerPresets = Get-RouterModels $Presets
foreach ($id in $routerPresets.Keys) {
    $builtIn = $routerPresets[$id]
    $p = $builtIn.Clone()
    Set-LoadSettings 'router' $p (Get-SavedSettings 'router' $id $builtIn $Saved)
    # The same rule start-router.ps1 uses for Reserve GPU 0: a device line, and every device line names CUDA1.
    $devices = @($p['device'], $p['spec-draft-device']) | Where-Object { $_ }
    $gpu1 = $p['device'] -and -not ($devices | Where-Object { $_ -ne 'CUDA1' })
    $drafter = switch ($p['spec-type']) { 'draft-mtp' { 'mtp' } 'draft-dflash' { 'dflash' } 'draft-dflash2' { 'dflash' } default { $null } }
    Add-Entry (New-Entry $id 'router' $id (Get-RouterContext $p) ([bool]$p['mmproj']) $gpu1 (Get-RouterThinking $p) $drafter $p['model']) (Get-RouterPaths $p) @() (Get-SettingRows 'router' $id $builtIn)
}
foreach ($s in Get-StrataConfigs $StrataDir $Saved) {
    Add-Entry (New-Entry $s.Size 'strata' $s.ModelName $s.Context $s.Vision $s.Gpu1 $null $null $s.Weights) $s.Paths $s.Extras (Get-SettingRows 'strata' $s.Size $s.Model)
}
$ninferDir = Get-NinferDir $NinferScript
$caches = [Collections.Generic.List[object]]::new()
foreach ($n in Get-NinferProfiles $NinferProfiles $Saved) {
    $cache = Join-Path $ninferDir "cache\$($n.Profile).pfx"
    Add-Entry (New-Entry $n.Profile 'ninfer' $n.Id $n.Context $n.Vision $n.Gpu1 $null $null $n.File) (Join-Path $ninferDir $n.File) $cache (Get-SettingRows 'ninfer' $n.Profile $n.Model)
    if (Test-Path -LiteralPath $cache) {
        $caches.Add([ordered]@{ profile = $n.Profile; path = [IO.Path]::GetFullPath($cache); bytes = (Get-Item -LiteralPath $cache).Length })
    }
}

# A file is one file id however many hardlinks name it; a missing one is keyed by its path.
$users = @{}
$facts = for ($i = 0; $i -lt $entries.Count; $i++) {
    $seen = [ordered]@{}
    foreach ($f in Get-FileFacts ($refs[$i].Paths + $refs[$i].Extras)) { $seen[$f.Id ?? $f.Path] ??= $f }
    foreach ($key in $seen.Keys) {
        if (-not $users.Contains($key)) { $users[$key] = [Collections.Generic.List[string]]::new() }
        $users[$key].Add($entries[$i].id)
    }
    , @($seen.Values)
}
# --- Files no entry uses: a candidate folder none of whose files (by file id) an entry uses is one row; a partly used
# one lists its unused files of 1 MiB or more (configs, readmes and .done markers are not worth a row).
# A hub blob and its link in a repo folder are two rows but one file, so the total counts each file id once.
$unused = [Collections.Generic.List[object]]::new()
$unusedFiles = @{}
# A GGUF shard set is one install to Strata's setup even when a config runs one shard alone (Qwen4's shard 2), so no
# shard of a set with a shard in use is offered: setup would download it again.
# A hub blob is named by its hash, so a file's set comes from whichever of its links carries a shard name.
$shardSet = '^(.*)-\d{5}-of-(\d{5})\.gguf$'
function Get-ShardSets([string[]]$Paths) {
    foreach ($path in $Paths) { if ($path -match $shardSet) { $Matches[1] + '|' + $Matches[2] } }
}
$usedShardSets = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
foreach ($set in Get-ShardSets ($facts | ForEach-Object { $_ } | ForEach-Object Links)) { $null = $usedShardSets.Add($set) }
function Test-InUse($Fact) {
    $users.Contains($Fact.Id) -or @(Get-ShardSets (@($Fact.Links) + $Fact.Path) | Where-Object { $usedShardSets.Contains($_) }).Count -gt 0
}
function Add-UnusedRow([string]$Path, [bool]$Folder, [string]$Note, $Facts) {
    $bytes = [long]0
    foreach ($f in $Facts) {
        if ($unusedFiles.ContainsKey($f.Id)) { $bytes += $unusedFiles[$f.Id]; continue }
        $unusedFiles[$f.Id] = $f.Bytes
        $bytes += $f.Bytes
    }
    $unused.Add([ordered]@{ path = $Path; bytes = $bytes; folder = $Folder; note = $Note })
}
function Add-Unused([string]$Path, [string]$Note) {
    $item = Get-Item -LiteralPath $Path -Force
    $facts = @(Get-FileFacts $item.FullName)
    $free = @($facts | Where-Object { -not (Test-InUse $_) } | Group-Object Id | ForEach-Object { $_.Group[0] })
    if ($item.PSIsContainer -and $facts.Count -and $free.Count -eq @($facts | Group-Object Id).Count) {
        Add-UnusedRow $item.FullName $true $Note $free
        return
    }
    foreach ($f in $free | Where-Object Bytes -ge 1MB) { Add-UnusedRow $f.Path $false $Note @($f) }
}
function Get-Children([string]$Dir, [string]$Filter = '*') {
    if (Test-Path -LiteralPath $Dir) { Get-ChildItem -LiteralPath $Dir -Filter $Filter -Force }
}
# models\llm holds <publisher>\<repo> folders and the hub's models--* folders; xet is a download cache.
foreach ($publisher in Get-Children $ModelsDir | Where-Object { $_.PSIsContainer -and $_.Name -notin 'hub', 'xet' }) {
    Get-Children $publisher.FullName | Where-Object PSIsContainer | ForEach-Object { Add-Unused $_.FullName 'LM Studio or another app may use it.' }
}
Get-Children (Join-Path $ModelsDir 'hub') 'models--*' | Where-Object PSIsContainer |
    ForEach-Object { Add-Unused $_.FullName 'LM Studio or another app may use it.' }
# Not mtp: it is setup's store, which rebuilds the rt folder the configs name from the rest and fetches what is missing.
foreach ($sub in 'models', 'packs') {
    Get-Children (Join-Path $StrataDataDir $sub) | ForEach-Object { Add-Unused $_.FullName 'In no Strata config; Strata setup may download it again.' }
}
Get-Children (Join-Path $ninferDir 'models') | ForEach-Object { Add-Unused $_.FullName 'No ninfer profile uses it.' }
Get-Children (Join-Path $ninferDir 'cache') | ForEach-Object { Add-Unused $_.FullName 'Context cache of a removed profile.' }
# Build folders hold no model file, so they go by name: every one but the one start-ninfer.ps1 runs.
$builds = Get-NinferBuilds $NinferScript
foreach ($dir in Get-Children $ninferDir | Where-Object {
        $_.PSIsContainer -and ($_.Name -like 'ninfer-*' -or $_.Name -eq '_download') -and $_.Name -notin $builds }) {
    $bytes = [long](Get-ChildItem -LiteralPath $dir.FullName -File -Recurse -Force | Measure-Object Length -Sum).Sum
    Add-UnusedRow $dir.FullName $true 'Old ninfer build or download.' @([pscustomobject]@{ Id = $dir.FullName; Bytes = $bytes })
}

function Get-Sum($Files) { [long]($Files | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum }
for ($i = 0; $i -lt $entries.Count; $i++) {
    $entry = $entries[$i]
    $files = @(foreach ($f in $facts[$i]) {
        $file = [ordered]@{ path = $f.Path; bytes = $f.Bytes; links = $f.Links
            sharedWith = @($users[$f.Id ?? $f.Path] | Where-Object { $_ -ne $entry.id }) }
        if ($f.Missing) { $file.missing = $true }
        $file
    })
    $entry.location = if ($refs[$i].Paths) { Split-Path ([IO.Path]::GetFullPath($refs[$i].Paths[0])) }
    $entry.files = $files
    $entry.bytes = Get-Sum $files
    $entry.freeBytes = Get-Sum ($files | Where-Object { -not $_.sharedWith.Count })
}

$catalog = [ordered]@{
    generated  = (Get-Date).ToString('o')
    entries    = $entries
    missing    = $missing
    families   = $meta.families ?? @{}
    benchmarks = $meta.benchmarks ?? @{}
    unused     = $unused
    unusedBytes = [long]($unusedFiles.Values | Measure-Object -Sum).Sum
    caches     = $caches
}
New-Item -ItemType Directory -Force (Split-Path $Out) | Out-Null
# Written beside the catalog, then moved over it, so a reader never sees a half-written file.
$partial = "$Out.partial"
Set-Content -Path $partial -Value ($catalog | ConvertTo-Json -Depth 8) -Encoding utf8NoBOM
Move-Item -Force $partial $Out
if ($missing.Count) { Write-Warning "No model-catalog.json row for: $($missing -join ', ')" }
