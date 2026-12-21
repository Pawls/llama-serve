# Tests for remove-model.ps1 on fixture files in a temp folder: what a preview lists and that it changes nothing, then
# what each removal deletes (every hardlink and hub snapshot link, never a file another entry uses) and how it edits
# presets.ini, model-catalog.json, ninfer-profiles.json and the Pi and VS Code files, character for character. Each run
# is a child pwsh, as the tray runs it, and its whole stdout must parse as one JSON object. Run by
# test-model-finder.ps1; exits 1 when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$Script = Join-Path $Root 'remove-model.ps1'
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    $a = ConvertTo-Json -InputObject $Actual -Compress -Depth 5
    $e = ConvertTo-Json -InputObject $Expected -Compress -Depth 5
    if ($a -ceq $e) { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected $e`n        actual   $a"; $script:Failures++ }
}

function Lf([string]$Text) { $Text -replace "`r`n", "`n" }
function Crlf([string]$Text) { (Lf $Text) -replace "`n", "`r`n" }
# VS Code's file is tab-indented; the fixtures below are written with two spaces per level.
function Tabs([string]$Text) { (Lf $Text) -replace '  ', "`t" }

$disk = Join-Path ([IO.Path]::GetTempPath()) "remove-model-test-$PID"
function Put([string]$Rel, [int]$Bytes) {
    $path = Join-Path $disk $Rel
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllBytes($path, [byte[]]::new($Bytes))
    $path
}
function Save([string]$Path, [string]$Text) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    [IO.File]::WriteAllText($Path, $Text)
}
function Text([string]$Path) { [IO.File]::ReadAllText($Path) }
# Get-Item, not Test-Path: a dangling symlink still exists.
function Exists([string]$Path) { [bool](Get-Item -LiteralPath $Path -Force -ErrorAction SilentlyContinue) }
function Snapshot {
    Get-ChildItem -LiteralPath $disk -Recurse -Force | Sort-Object FullName | ForEach-Object {
        if ($_.LinkType -eq 'SymbolicLink') { "$($_.FullName) -> $($_.Target)" }
        elseif ($_.PSIsContainer) { $_.FullName }
        else { "$($_.FullName) $((Get-FileHash -LiteralPath $_.FullName -Algorithm MD5).Hash)" }
    }
}
function Fwd([string]$Path) { $Path -replace '\\', '/' }

try {
    # Router files: shard 1 is a hardlink of a hub blob that two snapshots link to; mm.gguf is shared with keep-a.
    $hub = Join-Path $disk 'llm\hub\models--pub--v'
    $blob = Put 'llm\hub\models--pub--v\blobs\sha1' 1000
    Put 'llm\hub\models--pub--v\refs\main' 5 | Out-Null
    $v1 = Join-Path $disk 'llm\pub\victim\v-00001-of-00002.gguf'
    New-Item -ItemType Directory -Force (Split-Path $v1) | Out-Null
    New-Item -ItemType HardLink -Path $v1 -Target $blob | Out-Null
    $v2 = Put 'llm\pub\victim\v-00002-of-00002.gguf' 2000
    $snap1 = Join-Path $hub 'snapshots\rev1\v-00001-of-00002.gguf'
    $snap2 = Join-Path $hub 'snapshots\rev2\v-00001-of-00002.gguf'
    foreach ($link in $snap1, $snap2) {
        New-Item -ItemType Directory -Force (Split-Path $link) | Out-Null
        [IO.File]::CreateSymbolicLink($link, '..\..\blobs\sha1') | Out-Null
    }
    $mm = Put 'llm\pub\shared\mm.gguf' 300
    $a = Put 'llm\pub\shared\a.gguf' 400
    $last = Put 'llm\pub\last\last.gguf' 500
    $lastMm = Put 'llm\pub\last\last-mm.gguf' 60

    $pHead = Lf @"
; Fixture presets.

[*]
ctx-size = 4096

; keep-a: first preset.
[keep-a]
model = $(Fwd $a)
mmproj = $(Fwd $mm)
ctx-size = 8192


"@
    $pVictim = Lf @"
; victim: two comment
; lines above it.
[victim]
model = $(Fwd $v1)
mmproj = $(Fwd $mm)
; a comment inside victim
ctx-size = 8192


"@
    $pLast = Lf @"
; last: at the end.
[last]
model = $(Fwd $last)
mmproj = $(Fwd $lastMm)
ctx-size = 8192

"@
    $presets = Join-Path $disk 'presets.ini'
    Save $presets ($pHead + $pVictim + $pLast)

    $mHead = Lf @'
{
  "_about": "Fixture.",
  "entries": {

'@
    $mTail = Lf @'
  },
  "families": {
    "victim": { "source": "https://example.test/v" }
  }
}

'@
    $mKeepA = '    "keep-a": { "family": "victim", "description": "A." }'
    $mVictim = "    `"victim`": { `"family`": `"fam-v`", `"description`": `"V.`" },`n"
    $mSwift = "    `"ink-swift`": { `"family`": `"fam-i`" },`n"
    $mLast = "    `"last`": { `"family`": `"fam-l`" }`n"
    $metadata = Join-Path $disk 'model-catalog.json'
    Save $metadata ($mHead + $mKeepA + ",`n" + $mVictim + $mSwift + $mLast + $mTail)

    # Strata: qa and qb share a model id and a pack folder; qc is alone and has a learned profile, and reads an expert
    # profile the clone's git tracks (upstream's data\expert-profile.bin).
    $strataDir = Join-Path $disk 'strata-root\terminal'
    $qa = Put 's\qa\qa.gguf' 700
    $qb = Put 's\qb\qb.gguf' 710
    $packFile = Put 's\packq\p.bin' 20
    $packTok = Put 's\packq\tok\t.json' 10
    $qc = Put 's\qc\qc.gguf' 720
    $learned = Put 'strata-root\learned-qc.bin' 40
    $tracked = Put 'strata-root\terminal\data\expert-profile.bin' 30
    git -C (Join-Path $disk 'strata-root') init -q
    git -C (Join-Path $disk 'strata-root') add 'terminal/data/expert-profile.bin'
    $strataScript = Join-Path $disk 'start-strata.ps1'
    Save $strataScript "param([string]`$Model = 'qc')`n"
    foreach ($size in 'qa', 'qb', 'qc') {
        $cfg = [ordered]@{ model_name = if ($size -eq 'qc') { 'q-alone' } else { 'q-shared' }
            args = @('--max-context', '262144', '--native', (Join-Path $disk "s\$size\$size.gguf")) }
        if ($size -ne 'qc') { $cfg.args += @('--pack', (Join-Path $disk 's\packq')) }
        else { $cfg.expert_profile_save = 'learned-qc.bin'; $cfg.args += @('--expert-profile', $tracked) }
        Save (Join-Path $strataDir "strata-$size.json") ($cfg | ConvertTo-Json)
        Save (Join-Path $strataDir "run-$size.bat") '@echo off'
    }
    Save (Join-Path $strataDir 'strata-qa.log') 'log'
    Save (Join-Path $strataDir 'strata-qa.json.bak') '{}'

    # ninfer: ink and ink-2gpu run one file; ink-swift has its own; each has a cache file except ink-2gpu.
    $ninferScript = Join-Path $disk 'start-ninfer.ps1'
    Save $ninferScript "`$NinferDir = '$disk\n'`n"
    $ink = Put 'n\models\ink\ink.ninfer' 600
    $sw = Put 'n\models\swift\sw.ninfer' 700
    $swCache = Put 'n\cache\ink-swift.pfx' 70
    $inkCache = Put 'n\cache\ink.pfx' 80
    $nHead = Lf @'
{
  "_about": "Fixture.",
  "profiles": {

'@
    $nInk = Lf @'
    "ink": {
      "modelId": "inkling-2-mini", "label": "Ink on GPU 1", "build": "all",
      "file": "models\\ink\\ink.ninfer", "context": 262144, "gpus": ""
    },

'@
    $nSwift = Lf @'
    "ink-swift": {
      "modelId": "inkling-2-mini-swift", "label": "Swift ink on GPU 1", "build": "all",
      "file": "models\\swift\\sw.ninfer", "context": 262144, "gpus": "", "effort": "max"
    },

'@
    $n2gpu = Lf @'
    "ink-2gpu": {
      "modelId": "inkling-2-mini-2gpu", "label": "Ink on both GPUs", "build": "all",
      "file": "models\\ink\\ink.ninfer", "context": 786432, "gpus": "--devices 1,0"
    }

'@
    $nTail = "  }`n}`n"
    $profiles = Join-Path $disk 'ninfer-profiles.json'
    Save $profiles ($nHead + $nInk + $nSwift + $n2gpu + $nTail)

    # Pi: CRLF, with comments that head a group, belong to one entry, or sit inside one.
    $piHead = Lf @'
{
  "providers": {
    "llama.cpp": {
      "modelOverrides": {
        // Pinned off: a group of two.

'@
    $piKeepA = '        "keep-a": { "reasoning": false }'
    $piVictim = "        `"victim`": { `"reasoning`": false },`n"
    $piLast = "        // last's own pin.`n        `"last`": { `"reasoning`": true }`n"
    $piStrata = Lf @'
      }
    },
    "strata": {
      "models": [

'@
    $piQShared = '        { "id": "q-shared", "name": "Q shared" }'
    $piQAlone = Lf @'
        {
          // A comment inside the element.
          "id": "q-alone",
          "name": "Q alone"
        }

'@
    $piNinfer = Lf @'
      ]
    },
    "ninfer": {
      "models": [

'@
    $piInk = "        { `"id`": `"inkling-2-mini`" },`n"
    $piSwift = Lf @'
        // Swift's own comment.
        {
          "id": "inkling-2-mini-swift"
        },

'@
    $piTail = Lf @'
        // Heads the two-GPU group.
        { "id": "inkling-2-mini-2gpu" },
        { "id": "inkling-2-mini-q8" }
      ]
    },
    "unsloth": { "models": [ { "id": "victim" } ] }
  }
}

'@
    $pi = Join-Path $disk 'pi\models.json'
    Save $pi (Crlf ($piHead + $piVictim + $piKeepA + ",`n" + $piLast + $piStrata + $piQShared + ",`n" + $piQAlone +
        $piNinfer + $piInk + $piSwift + $piTail))

    # VS Code: tabs, no final newline, no comments; the Anthropic group is not ours.
    $vRouter = Tabs @'
[
  {
    "name": "llama.cpp Router",
    "models": [
      {
        "id": "keep-a"
      }
'@
    $vVictim = Tabs @'
,
      {
        "id": "victim"
      }
'@
    $vStrata = Tabs @'

    ]
  },
  {
    "name": "Strata",
    "models": [
      {
        "id": "q-shared"
      }
'@
    $vQAlone = Tabs @'
,
      {
        "id": "q-alone"
      }
'@
    $vNinfer = Tabs @'

    ]
  },
  {
    "name": "ninfer",
    "models": [

'@
    $vSwift = Tabs @'
      {
        "id": "inkling-2-mini-swift"
      }

'@
    $vTail = Tabs @'
    ]
  },
  {
    "name": "Anthropic",
    "models": [
      {
        "id": "victim"
      }
    ]
  }
]
'@
    $vscode = Join-Path $disk 'vscode\chatLanguageModels.json'
    Save $vscode ($vRouter + $vVictim + $vStrata + $vQAlone + $vNinfer + $vSwift + $vTail)

    $opencode = Join-Path $disk 'opencode\opencode.jsonc'
    # Saved settings: the removed preset's row goes, another engine's row of the same name stays.
    $savedSettings = Join-Path $disk 'load-settings.saved.json'
    Save $savedSettings '{ "router": { "victim": { "ctx-size": 8192 }, "last": { "ctx-size": 8192 } }, "ninfer": { "victim": { "context": 8192 } } }'
    $fixtureArgs = @('-Presets', $presets, '-StrataDir', $strataDir, '-NinferScript', $ninferScript,
        '-NinferProfiles', $profiles, '-Metadata', $metadata, '-PiModels', $pi, '-VsCodeModels', $vscode,
        '-OpencodeConfig', $opencode, '-Saved', $savedSettings, '-ModelsDir', (Join-Path $disk 'llm'), '-StrataDataDir', (Join-Path $disk 'sd'))
    New-Item -ItemType Directory -Force (Split-Path $opencode) | Out-Null
    & pwsh -NoProfile -File (Join-Path $Root 'sync-opencode.ps1') -Config $opencode -StrataDir $strataDir -Presets $presets `
        -NinferProfiles $profiles -Saved none 3>$null | Out-Null
    function RouterIds { @((Get-Content $opencode -Raw | ConvertFrom-Json).providers.'llama-router'.models.PSObject.Properties.Name) }

    function Invoke-Remove([string]$Engine, [string]$Id, [switch]$Preview) {
        Invoke-Script (@('-Engine', $Engine, '-Id', $Id) + @(if ($Preview) { '-WhatIf' }))
    }
    function Invoke-Script([string[]]$Mode) {
        $argList = $Mode + $fixtureArgs
        $out = & pwsh -NoProfile -File $Script @argList 2>$null
        $code = $LASTEXITCODE
        $json = try { ($out -join "`n") | ConvertFrom-Json } catch { $null }
        if (-not $json) { Write-Host "        stdout was not one JSON object: $($out -join "`n")" }
        [pscustomobject]@{ Code = $code; Json = $json }
    }
    function Deleted($Run) { , @($Run.Json.deleted | Sort-Object) }

    Write-Host 'opencode front door'
    # The front door lists a later engine's id as <engine>/<id> only when an earlier engine has that id
    # (SwitchTarget.Add); after a removal the run.bat profile's id can stand alone.
    $doorProfiles = Join-Path $disk 'door\ninfer-profiles.json'
    Save $doorProfiles (@{ profiles = [ordered]@{
        'solo' = @{ modelId = 'solo-27b'; label = 'Solo on GPU 1'; build = 'all'; file = 'models\solo.ninfer'; context = 188416; gpus = ''; vision = $false }
        'dup'  = @{ modelId = 'keep-a'; label = 'Dup on GPU 1'; build = 'all'; file = 'models\dup.ninfer'; context = 188416; gpus = ''; vision = $false }
    } } | ConvertTo-Json -Depth 4)
    $doorConfig = Join-Path $disk 'door\opencode.jsonc'
    & pwsh -NoProfile -File (Join-Path $Root 'sync-opencode.ps1') -Config $doorConfig -StrataDir $strataDir -Presets $presets `
        -NinferProfiles $doorProfiles -Saved none 3>$null | Out-Null
    $doorIds = @((Get-Content $doorConfig -Raw | ConvertFrom-Json).providers.'llama-serve'.models.PSObject.Properties.Name)
    Check 'a run.bat profile is ninfer/<id> only when a router preset has the id' @($doorIds | Where-Object {
        $_ -in 'keep-a', 'solo-27b', 'ninfer/solo-27b', 'ninfer/keep-a' }) @('keep-a', 'solo-27b', 'ninfer/keep-a')
    # Sizes qa and qb both answer as q-shared (as Qwen4's two builds do). On :8411 the id cannot pick a size, so its
    # one entry names both; the front door lists each size as strata/<size> (SwitchTarget.Add), never the bare id.
    $door = (Get-Content $doorConfig -Raw | ConvertFrom-Json).providers
    Check 'Strata: a shared id is one entry whose name gives both sizes' @(
        @($door.strata.models.PSObject.Properties.Name), $door.strata.models.'q-shared'.name) @(
        @('q-shared', 'q-alone'), 'q-shared (Strata: qa or qb, whichever runs)')
    Check 'front door: each size sharing an id is strata/<size>, named for its size' @($doorIds | Where-Object { $_ -like '*q-*' -or $_ -like 'strata/*' } |
        ForEach-Object { $_; $door.'llama-serve'.models.$_.name }) @(
        'strata/qa', 'qa (Strata, front door)', 'strata/qb', 'qb (Strata, front door)', 'q-alone', 'q-alone (Strata, front door)')
    Remove-Item (Split-Path $doorConfig) -Recurse -Force

    Write-Host 'Preview'
    Check 'fixture: opencode lists the router presets before any removal' (RouterIds) @('keep-a', 'victim', 'last')
    $before = Snapshot
    $p = Invoke-Remove router victim -Preview
    Check 'preview: exit 0, dryRun' @($p.Code, $p.Json.dryRun, $p.Json.modelId) @(0, $true, 'victim')
    Check 'preview: the unshared files, sized' @($p.Json.delete | ForEach-Object { $_.path; $_.bytes }) @($v1, 1000, $v2, 2000)
    Check 'preview: shard 1 goes through its hub blob and both snapshot links' @(@($p.Json.delete)[0].links | Sort-Object) @(
        $blob, $snap1, $snap2, $v1 | Sort-Object)
    Check 'preview: the shared mmproj is kept, with the entry that keeps it' @($p.Json.keep | ForEach-Object { $_.path; $_.usedBy }) @(
        $mm, 'keep-a')
    Check 'preview: every file it would edit' @($p.Json.edits) @($presets, $metadata, $savedSettings, $pi, $vscode, $opencode)
    Check 'preview: bytes freed count the hardlinked shard once' $p.Json.bytesFreed 3000
    Check 'preview: says the router keeps the preset until it restarts' (@($p.Json.notes) -match 'next start').Count 1
    Check 'preview: deletes and edits nothing' (Snapshot) $before

    Write-Host 'Unknown entry'
    $u = Invoke-Remove router no-such-preset
    Check 'unknown id: exit 1, not_found, nothing changed' @($u.Code, $u.Json.error.type, (((Snapshot) -join '|') -eq ($before -join '|'))) @(
        1, 'not_found', $true)

    Write-Host 'Router'
    $r = Invoke-Remove router victim
    Check 'router: exit 0, deleted every link of both shards' @($r.Code, (Deleted $r)) @(0, @($blob, $snap1, $snap2, $v1, $v2 | Sort-Object))
    Check 'router: the shared mmproj and the other presets'' files stay' @((Exists $mm), (Exists $a), (Exists $last)) @($true, $true, $true)
    Check 'router: emptied folders go, a folder with other files stays' @((Exists (Split-Path $v1)), (Exists (Join-Path $hub 'blobs')),
        (Exists (Join-Path $hub 'snapshots')), (Exists $hub), (Exists (Split-Path $mm))) @($false, $false, $false, $true, $true)
    Check 'router: presets.ini loses the section and its comment block' (Text $presets) ($pHead + $pLast)
    Check 'router: model-catalog.json loses its entries row, not the family of that name' (Text $metadata) (
        $mHead + $mKeepA + ",`n" + $mSwift + $mLast + $mTail)
    $piAfterVictim = Crlf ($piHead + $piKeepA + ",`n" + $piLast + $piStrata + $piQShared + ",`n" + $piQAlone + $piNinfer + $piInk +
        $piSwift + $piTail)
    Check 'router: Pi loses the override under the group comment, which stays for the next pin; unsloth''s id stays' (Text $pi) $piAfterVictim
    $vAfterVictim = $vRouter + $vStrata + $vQAlone + $vNinfer + $vSwift + $vTail
    Check 'router: VS Code loses the router element and the comma before it; Anthropic''s id stays' (Text $vscode) $vAfterVictim
    $left = Get-Content $savedSettings -Raw | ConvertFrom-Json -AsHashtable
    Check 'router: its saved settings go, others stay' @(@($left.router.Keys), @($left.ninfer.Keys)) @(@('last'), @('victim'))
    Check 'router: opencode regenerated without it' (RouterIds) @('keep-a', 'last')

    Write-Host 'Strata'
    $s = Invoke-Remove strata qa
    Check 'Strata qa: its weights, config, run script, log and .bak go' @($s.Code, (Deleted $s)) @(0, @($qa,
        (Join-Path $strataDir 'run-qa.bat'), (Join-Path $strataDir 'strata-qa.json'), (Join-Path $strataDir 'strata-qa.json.bak'),
        (Join-Path $strataDir 'strata-qa.log') | Sort-Object))
    Check 'Strata qa: the pack qb uses is kept' @($s.Json.keep | ForEach-Object { $_.path; $_.usedBy }) @($packFile, 'qb', $packTok, 'qb')
    Check 'Strata qa: qb still serves q-shared, so only opencode is edited' @(@($s.Json.edits), (Text $pi), (Text $vscode)) @(
        @($opencode), $piAfterVictim, $vAfterVictim)
    Check 'Strata qa: opencode drops the name that gave both sizes' (Get-Content $opencode -Raw | ConvertFrom-Json).providers.strata.models.'q-shared'.name 'q-shared (Strata)'
    $s = Invoke-Script @('-Engine', 'strata', '-Id', 'qc', '-StrataScript', $strataScript)
    Check 'Strata qc: weights, learned profile, config and run script go' @($s.Code, (Deleted $s)) @(0, @($learned, $qc,
        (Join-Path $strataDir 'run-qc.bat'), (Join-Path $strataDir 'strata-qc.json') | Sort-Object))
    Check 'Strata qc: the expert profile the clone''s git tracks is kept, though no other size uses it' @(
        (Exists $tracked), @($s.Json.keep | ForEach-Object { $_.path; $_.usedBy })) @($true, @($tracked, 'the Strata clone (git tracks it)'))
    Check 'Strata qc: says start-strata.ps1 still defaults to it' (@($s.Json.notes) -match "start-strata\.ps1 defaults to 'qc'").Count 1
    $piAfterQc = Crlf ($piHead + $piKeepA + ",`n" + $piLast + $piStrata + $piQShared + "`n" + $piNinfer + $piInk + $piSwift + $piTail)
    Check 'Strata qc: Pi loses the last element with its inner comment, and the comma before it' (Text $pi) $piAfterQc
    $vAfterQc = $vRouter + $vStrata + $vNinfer + $vSwift + $vTail
    Check 'Strata qc: VS Code loses its element' (Text $vscode) $vAfterQc

    Write-Host 'ninfer'
    $n = Invoke-Remove ninfer ink-swift
    Check 'ninfer ink-swift: its file and cache go, and its emptied folder' @($n.Code, (Deleted $n), (Exists (Split-Path $sw))) @(
        0, @($swCache, $sw | Sort-Object), $false)
    Check 'ninfer ink-swift: its profile block goes' (Text $profiles) ($nHead + $nInk + $n2gpu + $nTail)
    Check 'ninfer ink-swift: VS Code''s ninfer group is left empty' (Text $vscode) ($vRouter + $vStrata + $vNinfer + $vTail)
    $n = Invoke-Remove ninfer ink
    Check 'ninfer ink: the file ink-2gpu runs is kept, the cache goes' @($n.Code, (Deleted $n), @($n.Json.keep | ForEach-Object {
        $_.path; $_.usedBy })) @(0, @($inkCache), @($ink, 'ink-2gpu'))
    Check 'ninfer ink: says the next profile becomes the default' (@($n.Json.notes) -match 'ink-2gpu').Count 1
    Check 'ninfer ink: the first profile block goes' (Text $profiles) ($nHead + $n2gpu + $nTail)
    Check 'ninfer: Pi loses Swift''s element with its own comment, the group heading stays' (Text $pi) (Crlf ($piHead + $piKeepA +
        ",`n" + $piLast + $piStrata + $piQShared + "`n" + $piNinfer + $piTail))
    $before = Snapshot
    $n = Invoke-Remove ninfer ink-2gpu
    Check 'ninfer: the last profile is refused, nothing changed' @($n.Code, $n.Json.error.type, (((Snapshot) -join '|') -eq ($before -join '|'))) @(
        1, 'last_profile', $true)

    Write-Host 'Failure part way'
    $presetsBefore = Text $presets
    $lock = [IO.File]::Open($mm, 'Open', 'Read', 'ReadWrite')
    try { $f = Invoke-Remove router keep-a }
    finally { $lock.Dispose() }
    Check 'a file that cannot be deleted: exit 1, delete_failed, what went before it reported' @($f.Code, $f.Json.error.type, (Deleted $f)) @(
        1, 'delete_failed', @($a))
    Check 'a file that cannot be deleted: it stays, and no config is edited' @((Exists $mm), ((Text $presets) -ceq $presetsBefore)) @($true, $true)

    Write-Host 'Last section'
    $l = Invoke-Remove router last
    Check 'router last: both files and their folder go' @($l.Code, (Deleted $l), (Exists (Split-Path $last))) @(0, @($lastMm, $last | Sort-Object), $false)
    Check 'router last: the file ends after the section before it' (Text $presets) ($pHead.Substring(0, $pHead.Length - 1))
    Check 'router last: the last row goes with the comma before it' (Text $metadata) ($mHead + $mKeepA + "`n" + $mTail)
    Check 'router last: Pi loses its own comment and the comma before it' (Text $pi) (Crlf ($piHead + $piKeepA + "`n" + $piStrata +
        $piQShared + "`n" + $piNinfer + $piTail))

    Write-Host 'Files no model uses'
    # A repo folder whose only file is a hardlink of a hub blob with a snapshot link; nothing uses either.
    $orphanBlob = Put 'llm\hub\models--pub--orph\blobs\sha2' 3000
    $orphanFile = Join-Path $disk 'llm\pub\orphan\o.gguf'
    New-Item -ItemType Directory -Force (Split-Path $orphanFile) | Out-Null
    New-Item -ItemType HardLink -Path $orphanFile -Target $orphanBlob | Out-Null
    $orphanSnap = Join-Path $disk 'llm\hub\models--pub--orph\snapshots\r\o.gguf'
    New-Item -ItemType Directory -Force (Split-Path $orphanSnap) | Out-Null
    [IO.File]::CreateSymbolicLink($orphanSnap, '..\..\blobs\sha2') | Out-Null
    $mmx = Put 'sd\models\mmx.gguf' 2MB
    $mmxDone = Put 'sd\models\mmx.gguf.done' 0
    $before = Snapshot
    $u = Invoke-Script @('-UnusedPath', (Join-Path $disk 'llm\pub\orphan'), '-WhatIf')
    Check 'unused preview: exit 0, dryRun, the file through every link and the snapshot link, sized once' @($u.Code, $u.Json.dryRun,
        @($u.Json.delete).Count, @(@($u.Json.delete)[0].links | Sort-Object), $u.Json.bytesFreed) @(0, $true, 1,
        @($orphanBlob, $orphanFile, $orphanSnap | Sort-Object), 3000)
    Check 'unused preview: the scan''s note, no edits, nothing changed' @(@($u.Json.notes), @($u.Json.edits).Count,
        (((Snapshot) -join '|') -eq ($before -join '|'))) @(@('LM Studio or another app may use it.'), 0, $true)
    $u = Invoke-Script @('-UnusedPath', (Join-Path $disk 'llm\pub\orphan'))
    Check 'unused: deletes every link, then the repo folder and the emptied hub folder' @($u.Code, (Deleted $u),
        (Exists (Split-Path $orphanFile)), (Exists (Join-Path $disk 'llm\hub\models--pub--orph'))) @(0,
        @($orphanBlob, $orphanFile, $orphanSnap | Sort-Object), $false, $false)
    $u = Invoke-Script @('-UnusedPath', $mmx)
    Check 'unused: a file goes with its .done marker' @($u.Code, (Deleted $u), (Exists $mmx), (Exists $mmxDone)) @(
        0, @($mmx, $mmxDone | Sort-Object), $false, $false)
    $before = Snapshot
    foreach ($path in (Join-Path $disk 'llm\pub\shared'), $mm, (Join-Path $disk 'llm'), (Join-Path $disk 'opencode'), 'C:\Windows') {
        $u = Invoke-Script @('-UnusedPath', $path)
        Check "unused: refused, nothing changed: $path" @($u.Code, $u.Json.error.type, (((Snapshot) -join '|') -eq ($before -join '|'))) @(
            1, 'not_unused', $true)
    }

    Write-Host 'Context caches'
    $cache = Put 'n\cache\ink-2gpu.pfx' 90
    $notCache = Put 'n\cache\notes.txt' 5
    $outside = Put 'n\models\x.pfx' 7
    $before = Snapshot
    $c = Invoke-Script @('-CachePath', $cache, '-WhatIf')
    Check 'cache preview: exit 0, the file and its size, nothing changed' @($c.Code, $c.Json.dryRun, @($c.Json.delete).path,
        $c.Json.bytesFreed, (((Snapshot) -join '|') -eq ($before -join '|'))) @(0, $true, $cache, 90, $true)
    foreach ($path in $notCache, $outside, (Join-Path $disk 'n\cache\none.pfx'), (Join-Path $disk 'n\cache\..\models\x.pfx')) {
        $c = Invoke-Script @('-CachePath', $path)
        Check "cache: refused, nothing changed: $path" @($c.Code, $c.Json.error.type, (((Snapshot) -join '|') -eq ($before -join '|'))) @(
            1, 'bad_cache_path', $true)
    }
    $c = Invoke-Script @('-CachePath', $cache)
    Check 'cache: cleared, its folder stays' @($c.Code, (Deleted $c), (Exists $cache), (Exists (Split-Path $cache))) @(
        0, @($cache), $false, $true)
}
finally { Remove-Item $disk -Recurse -Force -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$script:Failures check(s) failed."; exit 1 }
Write-Host 'All remove-model checks passed.'
