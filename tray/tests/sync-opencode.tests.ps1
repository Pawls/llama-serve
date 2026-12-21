# Tests for sync-opencode.ps1: each run writes a temp opencode config and the checks read it back. First on the
# fixtures (an output limit reaches the entry it names and its front-door entries, and no other model), then on the
# real launch files (Qwen4's and Qwen3.8-27B's limits are the model cards'). Run by test-model-finder.ps1; exits 1
# when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$Script = Join-Path $Root 'sync-opencode.ps1'
$Fixtures = Join-Path $PSScriptRoot 'fixtures'
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    if ("$Actual" -ceq "$Expected") { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected '$Expected'`n        actual   '$Actual'"; $script:Failures++ }
}

$out = Join-Path ([IO.Path]::GetTempPath()) "sync-opencode-test-$PID"
New-Item -ItemType Directory -Force $out | Out-Null
$script:Warnings = @()
function Sync([string]$Name, [hashtable]$Arguments) {
    $config = Join-Path $out "$Name.jsonc"
    # The record of the last started Strata size (logs\strata-size) must not reach a test.
    if (-not $Arguments.ContainsKey('StrataSize')) { $Arguments = $Arguments + @{ StrataSize = '' } }
    # Nor may the settings Paul saved.
    & $Script -Config $config -Saved '' @Arguments -WarningVariable +script:Warnings -WarningAction SilentlyContinue | Out-Null
    (Get-Content $config -Raw | ConvertFrom-Json -AsHashtable).providers
}
$fixtureSources = @{
    StrataDir = Join-Path $Fixtures 'strata'; Presets = Join-Path $Fixtures 'presets.ini'
    NinferProfiles = Join-Path $Fixtures 'ninfer-profiles.json'
}

try {
    Write-Host 'fixtures'
    $p = Sync 'fixtures' ($fixtureSources + @{ OutputLimits = @{ 'big-model' = 393216 } })
    Check 'Strata entry carries the output limit' $p.strata.models['big-model'].limit.output 393216
    Check 'front door, first size' $p.'llama-serve'.models['strata/big'].limit.output 393216
    Check 'front door, second size' $p.'llama-serve'.models['strata/big-gpu1'].limit.output 393216
    # Qwen4's high is one level below its top; a request's xhigh reaches every family (README § Strata, frontend.py's EFFORT).
    Check 'Strata offers xhigh' ($p.strata.models['big-model'].capabilities.reasoning.effort -join ',') 'low,medium,high,xhigh'
    Check 'and so does its front-door entry' ($p.'llama-serve'.models['strata/big'].capabilities.reasoning.effort -join ',') 'low,medium,high,xhigh'
    # :8411 cannot say which size runs. The largest keeps a 1M size usable; the client compacts on the server's overflow error.
    Check 'a shared id gets the largest context of its sizes' $p.strata.models['big-model'].limit.context 262144
    Check 'and each size on the front door its own' $p.'llama-serve'.models['strata/big-gpu1'].limit.context 131072
    Check 'a model without a limit gets none' $p.strata.models['blind-model'].limit.Contains('output') $false
    Check 'no warning when every limit names a Strata id' $script:Warnings.Count 0

    # A renamed id would drop the limit without a word; the script warns instead.
    $script:Warnings = @()
    Sync 'unknown' ($fixtureSources + @{ OutputLimits = @{ 'renamed-model' = 1000 } }) | Out-Null
    Check 'a limit for an id no Strata config has warns' ([bool]($script:Warnings -match 'renamed-model')) $true

    # Router presets and ninfer profiles get a limit by model file. Qwen/Qwen3.8-27B's model card (Best Practices §
    # Adequate Output Length): 262,144 reasoning + 131,072 answer.
    $p = Sync 'files' ($fixtureSources + @{ OutputLimits = @{} })
    Check 'ninfer Qwen3.8-27B carries the limit' $p.ninfer.models['qwen3.8-27b'].limit.output 393216
    Check 'and its front-door entry' $p.'llama-serve'.models['qwen3.8-27b'].limit.output 393216
    Check 'another ninfer model gets none' $p.ninfer.models['inkling-2-mini'].limit.Contains('output') $false
    # Muse Glimmer 1.5's chat template takes exactly these four and raises an error on any other.
    $glimmer = $p.'llama-router'.models['glimmer-dflash2']
    Check 'Glimmer 1.5 offers its template''s levels and no off switch' @(($glimmer.capabilities.reasoning.effort -join ','), [bool]$glimmer.capabilities.reasoning.toggle) @('low,medium,high,xhigh', $false)
    Check 'and carries its own limit' $glimmer.limit.output 131072
    Check 'a router preset of another model gets none' $p.'llama-router'.models['vision-mtp'].limit.Contains('output') $false

    # The pattern names a model file; a folder on its path (a drafter or distill stored under it) must not match.
    $script:Warnings = @()
    $p = Sync 'folder' ($fixtureSources + @{ OutputLimits = @{}; FileOutputLimits = @{ 'inkling2-iq4xs-20261124' = 1000 } })
    Check 'a folder name gives no limit' $p.ninfer.models['inkling-2-mini'].limit.Contains('output') $false
    Check 'a file pattern that matches nothing warns' ([bool]($script:Warnings -match 'inkling2-iq4xs-20261124')) $true

    # A size with several slots (--batch) keeps opencode's background compaction; every other entry turns it off with a
    # cache ttl too short for it to start (README § opencode). The global switch would turn it off for both.
    Write-Host 'slots'
    $slotDir = Join-Path $out 'strata'
    Copy-Item (Join-Path $Fixtures 'strata') $slotDir -Recurse
    Set-Content (Join-Path $slotDir 'strata-big-par3.json') '{ "model_name": "big-model", "gpu": [0, 1], "args": ["--max-context", "262144", "--vision", "--batch", "3"] }'
    Set-Content (Join-Path $slotDir 'run-big-par3.bat') ''
    # The engine also spells it --slots (Strata's BATCHING.md); a value that is not a number counts as one slot.
    Set-Content (Join-Path $slotDir 'strata-big-par2.json') '{ "model_name": "big-model", "gpu": 1, "args": ["--max-context", "131072", "--slots", "2"] }'
    Set-Content (Join-Path $slotDir 'strata-big-auto.json') '{ "model_name": "big-model", "gpu": 1, "args": ["--max-context", "131072", "--batch", "auto"] }'
    Set-Content (Join-Path $slotDir 'run-big-par2.bat') ''
    Set-Content (Join-Path $slotDir 'run-big-auto.bat') ''
    $seed = Join-Path $out 'slots.jsonc'
    Set-Content $seed '{ "compaction": { "background": false }, "mcp": { "kept": true } }'
    $script:Warnings = @()
    $slotSources = $fixtureSources.Clone()
    $slotSources.StrataDir = $slotDir
    $p = Sync 'slots' ($slotSources + @{ OutputLimits = @{} })
    $written = Get-Content $seed -Raw | ConvertFrom-Json -AsHashtable
    function Ttl($Model) { $Model.settings.cache.ttl }
    $door = $p.'llama-serve'.models
    Check 'the 3-slot size has no ttl' (Ttl $door['strata/big-par3']) ''
    Check 'its name says 3 slots' $door['strata/big-par3'].name 'big-par3, 3 slots (Strata, front door)'
    Check 'a one-slot size of the same id has the ttl' (Ttl $door['strata/big']) '1s'
    Check 'the shared id on :8411 has the ttl' (Ttl $p.strata.models['big-model']) '1s'
    Check 'another Strata model has the ttl' (Ttl $door['blind-model']) '1s'
    Check 'a router preset has the ttl' (Ttl $p.'llama-router'.models['vision-mtp']) '1s'
    Check 'and its front-door entry' (Ttl $door['vision-mtp']) '1s'
    # ninfer rejects any other prompt_cache_options.ttl ("must be '30m'"), so its entries keep opencode's own value.
    Check 'a ninfer profile has the 30m ttl' (Ttl $p.ninfer.models['inkling-2-mini']) '30m'
    Check 'and its front-door entry' (Ttl $door['inkling-2-mini']) '30m'
    Check 'a size spelled --slots counts too' (Ttl $door['strata/big-par2']) ''
    Check 'and is named by its slots' $door['strata/big-par2'].name 'big-par2, 2 slots (Strata, front door)'
    Check 'a slot count that is not a number is one slot' (Ttl $door['strata/big-auto']) '1s'
    Check 'and warns' ([bool]($script:Warnings -match 'big-auto')) $true
    # The 1 s ttl would also set opencode's keep-alive interval, so warming is pinned off beside it.
    Check 'a ttl entry never warms its cache' $p.ninfer.models['inkling-2-mini'].settings.cache.warming $false
    Check 'the global background switch is gone' ($written.Contains('compaction')) $false
    Check 'other keys are kept' $written.mcp.kept $true

    # start-strata.ps1 names the size it starts (sync-strata-size.ps1), and :8411 then serves that one: the shared
    # id takes its context, pictures and slots instead of the largest of them all.
    Write-Host 'started size'
    $shared = { param($size) (Sync "started-$size" ($slotSources + @{ OutputLimits = @{}; StrataSize = $size })) }
    $nameBefore = $p.strata.models['big-model'].name
    $p = & $shared 'big-par2'
    Check 'the shared id takes the started size''s context' $p.strata.models['big-model'].limit.context 131072
    Check 'and its slots: no ttl on a multi-slot size' (Ttl $p.strata.models['big-model']) ''
    Check 'and its pictures' ($p.strata.models['big-model'].capabilities.input -join ',') 'text'
    Check 'the name is the one written with no started size' $p.strata.models['big-model'].name $nameBefore
    Check 'front-door entries keep their own size' $p.'llama-serve'.models['strata/big'].limit.context 262144
    Check 'another model is untouched' $p.strata.models['blind-model'].limit.context 98304
    $p = & $shared 'big-gpu1'
    Check 'a one-slot started size keeps the ttl' (Ttl $p.strata.models['big-model']) '1s'
    Check 'and gives its context' $p.strata.models['big-model'].limit.context 131072
    $p = & $shared 'gone'
    Check 'a size no config has leaves the largest context' $p.strata.models['big-model'].limit.context 262144
    Check 'and the ttl' (Ttl $p.strata.models['big-model']) '1s'
    # The started size of another model says nothing about this id.
    $p = & $shared 'blind'
    Check 'another model''s size leaves the largest context' $p.strata.models['big-model'].limit.context 262144

    # Qwen's model card (Qwen/Qwen4-35B-A3B, Best Practices § Adequate Output Length): 262,144 reasoning + 131,072 answer.
    # Sizes come from the installed configs, so deleting one build does not fail the test.
    # opencode reloads its config whenever the file is written, so a run that changes nothing must not write it.
    Write-Host 'unchanged'
    $same = Join-Path $out 'same.jsonc'
    $arguments = $fixtureSources + @{ Saved = ''; OutputLimits = @{}; StrataSize = ''; Config = $same }
    & $Script @arguments | Out-Null
    $stamp = [datetime]'2020-01-01'
    (Get-Item $same).LastWriteTime = $stamp
    $said = & $Script @arguments
    Check 'a second run with the same sources leaves the file alone' (Get-Item $same).LastWriteTime $stamp
    Check 'and says nothing was written' ([bool]($said -match '^Wrote')) $false
    $said = & $Script @arguments -StrataSize 'big-gpu1'
    Check 'a run that changes an entry writes it' ([bool]($said -match '^Wrote')) $true

    Write-Host 'real launch files'
    . (Join-Path $Root 'model-sources.ps1')
    . (Join-Path $Root 'strata-dir.ps1')
    $qwen4 = 'qwen4-35b-a3b-ud-q4_k_xl'
    $sizes = @(Get-StrataConfigs $StrataDir | Where-Object ModelName -eq $qwen4)
    if (-not $sizes) { Write-Host "  skip  no Strata config serves $qwen4" }
    else {
        $script:Warnings = @()
        $p = Sync 'real' @{}
        Check 'Qwen4 on Strata' $p.strata.models[$qwen4].limit.output 393216
        foreach ($s in $sizes) {
            $door = $p.'llama-serve'.models
            $entry = if ($door.Contains("strata/$($s.Size)")) { $door["strata/$($s.Size)"] } else { $door[$qwen4] }
            Check "Qwen4 $($s.Size) on the front door" $entry.limit.output 393216
        }
        Check 'no warning on the real files' $script:Warnings.Count 0
    }

    # As above, a removed model skips its checks instead of failing them.
    $script:Warnings = @()
    $p = Sync 'real-27b' @{}
    $presets = Get-RouterPresets (Join-Path $Root 'presets.ini')
    $ids = @($presets.Keys | Where-Object { $presets[$_]['model'] -match 'Qwen3\.8-27B' })
    if (-not $ids) { Write-Host '  skip  no router preset serves Qwen3.8-27B' }
    foreach ($id in $ids) {
        Check "$id on the router" $p.'llama-router'.models[$id].limit.output 393216
        Check "$id on the front door" $p.'llama-serve'.models[$id].limit.output 393216
    }
    if ($ids) { Check 'no file-pattern warning on the real files' ([bool]($script:Warnings -match 'FileOutputLimits')) $false }
}
finally { Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$($script:Failures) check(s) failed"; exit 1 }
Write-Host 'All sync-opencode checks passed.'
