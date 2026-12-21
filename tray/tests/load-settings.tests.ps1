# Tests for the load settings (load-settings.ps1, write-router-presets.ps1, client-context.ps1) and what the launch
# scripts and the catalog make of them, on files in a temp folder. Starts nothing. Run by test-model-finder.ps1; exits 1
# when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
. (Join-Path $Root 'model-sources.ps1')
. (Join-Path $Root 'load-settings.ps1')
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    $a = ConvertTo-Json -InputObject $Actual -Compress -Depth 8
    $e = ConvertTo-Json -InputObject $Expected -Compress -Depth 8
    if ($a -ceq $e) { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected $e`n        actual   $a"; $script:Failures++ }
}
function Get-Failure([scriptblock]$Body) {
    try { $null = & $Body; '' } catch { $_.Exception.Message }
}
# One group's error is one failure, so the others still run.
function Test-Group([string]$Name, [scriptblock]$Body) {
    Write-Host $Name
    try { . $Body } catch { Write-Host "  FAIL  $Name threw: $($_.Exception.Message)"; $script:Failures++ }
}

$out = Join-Path ([IO.Path]::GetTempPath()) "load-settings-test-$PID"
New-Item -ItemType Directory -Force $out | Out-Null
$presets = Join-Path $out 'presets.ini'
$saved = Join-Path $out 'saved.json'
$once = Join-Path $out 'once.json'
$run = Join-Path $out 'presets.run.ini'
$record = Join-Path $out 'running-router.json'
$iniText = @'
; top comment
[*]
jinja = true
cache-type-k = q8_0
parallel = 1

; first model's comment
[one]
model = F:/m/one.gguf
device = CUDA1
ctx-size = 262144
ubatch-size = 512
spec-type = draft-dflash2
spec-draft-n-max = 4
temp = 1.0
chat-template-kwargs = {"enable_thinking": true, "reasoning_effort": "xhigh"}

; second model's comment
[two]
model = F:/m/two.gguf
tensor-split = 0.45,0.55
ctx-size = 131072
'@ -replace "`r`n", "`n"
try {
    [IO.File]::WriteAllText($presets, $iniText)
    function Save-Json([string]$Path, $Value) { Set-Content $Path ($Value | ConvertTo-Json -Depth 8) }
    function Write-Presets([hashtable]$More = @{}) {
        $arguments = @{ Presets = $presets; Saved = $saved; Out = $run; Record = $record; IdleMinutes = 0; ReserveGpu0 = $false }
        foreach ($key in $More.Keys) { $arguments[$key] = $More[$key] }
        $null = & (Join-Path $Root 'write-router-presets.ps1') @arguments
        [IO.File]::ReadAllText($run)
    }

    Test-Group 'Router presets' {
        Check 'nothing saved: the generated file is presets.ini, byte for byte' (Write-Presets) $iniText

        # As start-router.ps1 and the tray run it: the idle time and Reserve GPU 0 come from tray-settings.json, where a
        # setting never touched is absent.
        $null = & pwsh -NoProfile -File (Join-Path $Root 'write-router-presets.ps1') -Presets $presets -Saved $saved -Out $run -Record $record 2>&1
        Check 'it runs without the tray''s two options given' $LASTEXITCODE 0

        Save-Json $saved @{ router = @{ one = @{ 'ctx-size' = 327680; 'ubatch-size' = 1024; 'cache-type-k' = 'f16'; 'chat-template-kwargs.reasoning_effort' = 'low' } } }
        $null = Write-Presets
        $written = Get-RouterPresets $run
        Check 'saved values replace the preset''s' @($written['one']['ctx-size'], $written['one']['ubatch-size']) @('327680', '1024')
        Check 'a value [*] sets is overridden in the section only' @($written['one']['cache-type-k'], $written['two']['cache-type-k'], @((Get-Content $run) -match '^cache-type-k').Count) @('f16', $null, 2)
        $kwargs = $written['one']['chat-template-kwargs'] | ConvertFrom-Json -AsHashtable
        Check 'the effort changes inside the JSON value and its other keys stay' @($kwargs.reasoning_effort, $kwargs.enable_thinking) @('low', $true)
        Check 'each key stands once in its section' @((Get-Content $run) -match '^ctx-size').Count 2
        Check 'the other model is untouched' $written['two']['ctx-size'] '131072'
        Check 'presets.ini itself is never written' ([IO.File]::ReadAllText($presets)) $iniText
        $seen = Get-Content $record -Raw | ConvertFrom-Json -AsHashtable
        Check 'the record names the changes in force' @($seen.once, $seen.settings.one.'ctx-size') @($null, 327680)

        Save-Json $once @{ engine = 'router'; id = 'one'; settings = @{ 'spec-draft-n-max' = 6 } }
        $null = Write-Presets @{ Settings = $once }
        $written = Get-RouterPresets $run
        Check 'a one-load set replaces the saved one' @($written['one']['spec-draft-n-max'], $written['one']['ctx-size']) @('6', '262144')
        Check 'and the record says whose it is' (Get-Content $record -Raw | ConvertFrom-Json).once 'one'
        $null = Write-Presets
        Check 'without it the saved values are back' (Get-RouterPresets $run)['one']['ctx-size'] '327680'

        Remove-Item $saved
        $text = Write-Presets @{ IdleMinutes = 5; ReserveGpu0 = $true }
        Check 'idle minutes reach [*]' ($text -match "\[\*\]`nsleep-idle-seconds = 300") $true
        Check 'Reserve GPU 0 keeps only CUDA1 presets' @((Get-RouterPresets $run).Keys) @('one')
    }

    Test-Group 'What is refused' {
        $one = (Get-RouterPresets $presets)['one']
        function Test-One($Settings) { Get-Failure { Confirm-LoadSettings 'router' $one $Settings } }
        Check 'an unlisted key' (Test-One @{ model = 'F:/x.gguf' }) "'model' is not a setting that can be changed."
        Check 'the device line' (Test-One @{ device = 'CUDA0' }) "'device' is not a setting that can be changed."
        Check 'a number out of range' (Test-One @{ 'ctx-size' = 9 }) 'Context (tokens) must be between 4096 and 1048576, not 9.'
        Check 'text for a number' (Test-One @{ 'ctx-size' = '262144 & calc' }) 'Context (tokens) must be a whole number, not 262144 & calc.'
        Check 'a fraction for a whole number' (Test-One @{ 'ubatch-size' = 512.5 }) 'Micro-batch must be a whole number, not 512.5.'
        Check 'a choice that is not offered' (Test-One @{ 'cache-type-k' = 'q1' }) 'KV cache, keys must be one of f16, q8_0, q5_1, q4_0, not q1.'
        Check 'an effort the template does not know' (Test-One @{ 'chat-template-kwargs.reasoning_effort' = 'max' }) 'Thinking effort must be one of low, medium, xhigh, not max.'
        Check 'a split that is not numbers' (Get-Failure { Confirm-LoadSettings 'router' (Get-RouterPresets $presets)['two'] @{ 'tensor-split' = '1,1" & calc' } }) 'Split between GPUs must be two or more numbers with commas, not 1,1" & calc.'
        Check 'a setting this model has no use for' (Test-One @{ 'tensor-split' = '1,1' }) "'tensor-split' does not apply to this model."
        Check 'a built-in value is dropped' (Confirm-LoadSettings 'router' $one @{ 'ctx-size' = 262144; temp = 1 }) ([ordered]@{})

        Save-Json $saved @{ router = @{ one = @{ 'ctx-size' = 9; 'ubatch-size' = 1024 } } }
        $null = Write-Presets @{ WarningAction = 'SilentlyContinue' }
        Check 'a bad saved value is left out with a warning, the good one applies' @((Get-RouterPresets $run)['one']['ctx-size', 'ubatch-size']) @('262144', '1024')
        Save-Json $once @{ engine = 'router'; id = 'one'; settings = @{ 'ctx-size' = 9 } }
        Check 'a bad one-load value stops the load' ((Get-Failure { Write-Presets @{ Settings = $once } }) -like 'Context*between*') $true
        Remove-Item $saved
    }

    Test-Group 'Strata' {
        $flash = '{ "model_name": "f", "reasoning_effort": "high", "sampling": { "temperature": 1.0 }, "args": ["--max-context", "262144", "--spec", "4", "--resident-experts", "--kv", "int8"], "args_written": ["--max-context", "262144", "--spec", "4"], "user_args": ["--spec", "5"] }'
        $config = $flash | ConvertFrom-Json -AsHashtable
        Check 'the built-in value is user_args'' where it has the flag, as Strata reads it' (Get-ModelSettings 'strata' $config | Where-Object key -eq '--spec').value 5
        Set-LoadSettings 'strata' $config (Confirm-LoadSettings 'strata' $config @{ '--max-context' = 131072; '--spec' = 6; '--resident-experts' = $false; 'sampling.temperature' = 0.7 })
        Check 'flags change in args' $config.args @('--max-context', '131072', '--spec', '6', '--kv', 'int8')
        # user_args beats args in Strata, so the flag must not stay there.
        Check 'and leave user_args' @($config.user_args) @()
        Check 'args_written keeps what setup wrote' $config.args_written @('--max-context', '262144', '--spec', '4')
        Check 'a config block value changes' $config.sampling.temperature 0.7
        Check 'Flash-Next offers no xhigh' (Get-Failure { Confirm-LoadSettings 'strata' ($flash | ConvertFrom-Json -AsHashtable) @{ reasoning_effort = 'xhigh' } }) 'Thinking effort must be one of low, medium, high, not xhigh.'
        $qwen4 = '{ "arch": "qwen4exp_q4_lite", "reasoning_effort": "xhigh", "effort": "xhigh", "args": [] }' | ConvertFrom-Json -AsHashtable
        Set-LoadSettings 'strata' $qwen4 (Confirm-LoadSettings 'strata' $qwen4 @{ reasoning_effort = 'high' })
        Check 'Qwen4''s two effort keys stay equal' @($qwen4.reasoning_effort, $qwen4.effort) @('high', 'high')

        $dir = Join-Path $out 'strata'
        New-Item -ItemType Directory -Force $dir | Out-Null
        Set-Content (Join-Path $dir 'strata-big.json') $flash
        Set-Content (Join-Path $dir 'run-big.bat') "@echo off`r`n`"python.exe`" `"server.py`" `"--config`" `"$dir\strata-big.json`" `"--port`" `"8411`""
        $gen = Join-Path $out 'strata-run'
        $before = [IO.File]::ReadAllText((Join-Path $dir 'strata-big.json'))
        Check 'no changes: the size''s own run script' (New-StrataRun -Size 'big' -StrataDir $dir -OutDir $gen -Settings @{}) (Join-Path $dir 'run-big.bat')
        $bat = New-StrataRun -Size 'big' -StrataDir $dir -OutDir $gen -Settings ([ordered]@{ '--max-context' = 131072 })
        Check 'with changes: a generated one' $bat (Join-Path $gen 'run-big.bat')
        # The tray reads the size from \strata-<size>.json on the server's command line.
        Check 'that names the generated config under the size''s own name' ((Get-Content $bat -Raw).Contains("`"$gen\strata-big.json`"")) $true
        Check 'which holds the change' (Get-Content (Join-Path $gen 'strata-big.json') -Raw | ConvertFrom-Json).args[1] '131072'
        Check 'the installed config is untouched' ([IO.File]::ReadAllText((Join-Path $dir 'strata-big.json'))) $before
        Set-Content (Join-Path $dir 'run-big.bat') '@echo off'
        Check 'a run script without the config path is refused' ((Get-Failure { New-StrataRun -Size 'big' -StrataDir $dir -OutDir $gen -Settings ([ordered]@{ '--spec' = 6 }) }) -like '*does not name*') $true
        Save-Json $saved @{ strata = @{ big = @{ '--max-context' = 98304 } } }
        Check 'readers see the saved context' (Get-StrataConfigs $dir $saved).Context 98304
        Check 'and the built-in one without the saved file' (Get-StrataConfigs $dir).Context 262144
        Remove-Item $saved
    }

    Test-Group 'ninfer' {
        $profilesFile = Join-Path $out 'ninfer-profiles.json'
        Set-Content $profilesFile '{ "profiles": { "p": { "modelId": "m", "label": "P", "file": "models\\p.ninfer", "context": 360448, "gpus": "", "effort": "max", "args": "--kv-dtype rk8v4 --temperature 1.0" } } }'
        $p = (Get-Content $profilesFile -Raw | ConvertFrom-Json -AsHashtable).profiles.p
        Set-LoadSettings 'ninfer' $p (Confirm-LoadSettings 'ninfer' $p @{ context = 262144; '--temperature' = 0.7; '--draft-tokens' = 5; vision = $false })
        Check 'args keep their other flags; a new one is added' $p.args '--kv-dtype rk8v4 --temperature 0.7 --draft-tokens 5'
        Check 'context and images' @($p.context, $p.vision) @(262144, $false)
        Save-Json $saved @{ ninfer = @{ p = @{ context = 131072 } } }
        Check 'readers see the saved context' (Get-NinferProfiles $profilesFile $saved).Context 131072
        Remove-Item $saved

        $start = Join-Path $Root 'start-ninfer.ps1'
        $command = & $start -Model inkling2-mini-swift -WhatIf -Saved $saved
        Check 'no changes: the installed profile''s flags and its cache file' @($command.Contains('--max-context 360448 '), $command.Contains('--prefix-cache-file')) @($true, $true)
        Save-Json $once @{ engine = 'ninfer'; id = 'inkling2-mini-swift'; settings = @{ context = 262144; '--kv-dtype' = 'mxfp8' } }
        $command = & $start -Model inkling2-mini-swift -WhatIf -Saved $saved -Settings $once
        # A .pfx restores only on the settings that wrote it, so a one-load change must not open it.
        Check 'a one-load change reaches the command and leaves the cache file alone' @($command.Contains('--max-context 262144 '), $command.Contains('--kv-dtype mxfp8'), $command.Contains('--prefix-cache-file')) @($true, $true, $false)
        $twoGpus = Join-Path $out 'two-gpu-profiles.json'
        $row = (Get-Content (Join-Path $Root 'ninfer-profiles.json') -Raw | ConvertFrom-Json -AsHashtable).profiles.'inkling2-mini-swift'
        $row.gpus = '--devices 1,0 --tensor-parallel --tensor-split 1,3'
        Save-Json $twoGpus @{ profiles = @{ both = $row } }
        Check 'a two-GPU profile''s split reaches the command' (& $start -Model both -WhatIf -Saved $saved -ProfilesFile $twoGpus).Contains(" $($row.gpus) ") $true
        Save-Json $once @{ engine = 'ninfer'; id = 'inkling2-mini-q8'; settings = @{} }
        Check 'settings for another model are refused' ((Get-Failure { & $start -Model inkling2-mini-swift -WhatIf -Saved $saved -Settings $once }) -like '*inkling2-mini-q8*') $true
    }

    Test-Group 'Catalog' {
        Save-Json $saved @{ router = @{ one = @{ 'ctx-size' = 327680 } } }
        $fixtures = Join-Path $PSScriptRoot 'fixtures'
        $catalogFile = Join-Path $out 'catalog.json'
        $null = & (Join-Path $Root 'model-catalog.ps1') -Out $catalogFile -Presets $presets -Saved $saved -StrataDir (Join-Path $fixtures 'strata') `
            -NinferScript (Join-Path $fixtures 'start-ninfer.ps1') -NinferProfiles (Join-Path $fixtures 'ninfer-profiles.json') `
            -Metadata (Join-Path $fixtures 'model-catalog.json') -ModelsDir (Join-Path $out 'none') -StrataDataDir (Join-Path $out 'none') 3>$null
        $catalog = Get-Content $catalogFile -Raw | ConvertFrom-Json
        $entry = $catalog.entries | Where-Object id -eq 'one'
        Check 'the saved context is the entry''s' $entry.context 327680
        $row = $entry.settings | Where-Object key -eq 'ctx-size'
        Check 'the setting keeps the built-in value beside the saved one' @($row.value, $row.saved) @(262144, 327680)
        Check 'effort options follow the model' ($entry.settings | Where-Object key -eq 'chat-template-kwargs.reasoning_effort').options @('low', 'medium', 'xhigh')
        Check 'a setting [*] gives has its value' ($entry.settings | Where-Object key -eq 'parallel').value 1
        Check 'a two-GPU split is not offered to a one-GPU preset' @($entry.settings | Where-Object key -eq 'tensor-split').Count 0
        Check 'each setting carries its label and range' @($row.label, $row.min, $row.common) @('Context (tokens)', 4096, $true)
        Remove-Item $saved
    }

    Test-Group 'Clients follow a saved context' {
        . (Join-Path $Root 'client-context.ps1')
        $vs = Join-Path $out 'vs.json'
        $entry = '{ "id": "one", "url": "http://127.0.0.1:PORT/v1", "maxInputTokens": 229376, "maxOutputTokens": 32768 }'
        $vsText = '[ { "models": [ ' + $entry.Replace('PORT', '8410') + ', ' + $entry.Replace('PORT', '8412') + ' ] } ]'
        [IO.File]::WriteAllText($vs, $vsText)
        $null = Set-VsCodeContext $vs 'one' 8410 327680
        Check 'VS Code: that engine''s entry only' ([IO.File]::ReadAllText($vs)) ($vsText.Replace('8410/v1", "maxInputTokens": 229376', '8410/v1", "maxInputTokens": 294912'))
        $pi = Join-Path $out 'pi.json'
        $piText = "{ // keep`n  `"key`": `"secret`", `"models`": [ { `"id`": `"m`", `"input`": [`"text`"], `"contextWindow`": 360448 }, { `"id`": `"m2`", `"contextWindow`": 1 } ] }"
        [IO.File]::WriteAllText($pi, $piText)
        $null = Set-PiContext $pi 'm' 262144
        Check 'Pi: that model''s window only' ([IO.File]::ReadAllText($pi)) ($piText.Replace('360448', '262144'))

        # The whole script: a saved ninfer context reaches VS Code, Pi and opencode, and a restore takes it back.
        $profilesFile = Join-Path $out 'clients-profiles.json'
        Set-Content $profilesFile '{ "profiles": { "p": { "modelId": "m", "label": "P", "file": "models\\p.ninfer", "context": 360448, "gpus": "", "args": "" } } }'
        $vsText = '[ { "id": "m", "url": "http://127.0.0.1:8412/v1", "maxInputTokens": 327680, "maxOutputTokens": 32768 } ]'
        [IO.File]::WriteAllText($vs, $vsText)
        [IO.File]::WriteAllText($pi, $piText)
        $opencode = Join-Path $out 'opencode.jsonc'
        Set-Content $opencode '{}'
        $sync = @{ Engine = 'ninfer'; Id = 'p'; Presets = $presets; NinferProfiles = $profilesFile; StrataDir = (Join-Path $PSScriptRoot 'fixtures/strata')
            Saved = $saved; OpencodeConfig = $opencode; VsCodeModels = $vs; PiModels = $pi }
        Save-Json $saved @{ ninfer = @{ p = @{ context = 262144 } } }
        $null = & (Join-Path $Root 'sync-clients.ps1') @sync 3>$null
        $limit = (Get-Content $opencode -Raw | ConvertFrom-Json -AsHashtable).providers.ninfer.models.m.limit.context
        Check 'a saved context reaches all three clients' @([IO.File]::ReadAllText($vs).Contains('"maxInputTokens": 229376'), [IO.File]::ReadAllText($pi).Contains('"contextWindow": 262144'), $limit) @($true, $true, 262144)
        Remove-Item $saved
        $null = & (Join-Path $Root 'sync-clients.ps1') @sync 3>$null
        Check 'a restore puts every number back' @([IO.File]::ReadAllText($vs), [IO.File]::ReadAllText($pi)) @($vsText, $piText)

        # The router divides ctx-size among its slots, so a client may fill one slot's share only.
        [IO.File]::WriteAllText($vs, '[ { "id": "one", "url": "http://127.0.0.1:8410/v1", "maxInputTokens": 229376, "maxOutputTokens": 32768 } ]')
        Save-Json $saved @{ router = @{ one = @{ parallel = 4 } } }
        $sync.Engine = 'router'; $sync.Id = 'one'
        $null = & (Join-Path $Root 'sync-clients.ps1') @sync 3>$null
        $limit = (Get-Content $opencode -Raw | ConvertFrom-Json -AsHashtable).providers.'llama-router'.models.one.limit.context
        Check 'with 4 slots VS Code and opencode get a quarter of 262,144' @([IO.File]::ReadAllText($vs).Contains('"maxInputTokens": 32768'), $limit) @($true, 65536)
        Remove-Item $saved
    }

    Test-Group 'The settings list' {
        $fields = (Get-Content (Join-Path $Root 'load-settings.json') -Raw | ConvertFrom-Json -AsHashtable).fields
        Check 'no path, address, device or command can be changed' @($fields.key | Where-Object { $_ -match 'model$|mmproj|device|host$|port|exe|before_load|env|cwd|log|gpu|path|file' }) @()
        . (Join-Path $Root 'strata-dir.ps1')
        $real = @(foreach ($e in (Get-RouterPresets (Join-Path $Root 'presets.ini')).GetEnumerator()) { @{ engine = 'router'; id = $e.Key; model = $e.Value } }) +
            @(foreach ($e in (Get-Content (Join-Path $Root 'ninfer-profiles.json') -Raw | ConvertFrom-Json -AsHashtable).profiles.GetEnumerator()) { @{ engine = 'ninfer'; id = $e.Key; model = $e.Value } }) +
            @(foreach ($f in Get-ChildItem (Join-Path $StrataDir 'strata-*.json')) { @{ engine = 'strata'; id = $f.BaseName; model = Get-Content $f -Raw | ConvertFrom-Json -AsHashtable } })
        $refused = foreach ($r in $real) {
            foreach ($s in Get-ModelSettings $r.engine $r.model | Where-Object { $null -ne $_.value }) {
                $message = Get-Failure { Confirm-LoadSettings $r.engine $r.model @{ $s.key = $s.value } }
                if ($message) { "$($r.id): $message" }
            }
        }
        Check 'every built-in value of the installed models is itself allowed' @($refused) @()
    }
}
finally { Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$($script:Failures) check(s) failed"; exit 1 }
Write-Host 'All load-settings checks passed.'
