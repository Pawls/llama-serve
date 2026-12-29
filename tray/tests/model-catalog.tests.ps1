# Tests for model-catalog.ps1: the builder's rules on tray\tests\fixtures, then a few entries of the real files
# checked against values read from them by hand. Run by test-model-finder.ps1; exits 1 when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$Fixtures = Join-Path $PSScriptRoot 'fixtures'
. (Join-Path $Root 'model-sources.ps1')
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    $a = ConvertTo-Json -InputObject $Actual -Compress -Depth 5
    $e = ConvertTo-Json -InputObject $Expected -Compress -Depth 5
    if ($a -ceq $e) { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected $e`n        actual   $a"; $script:Failures++ }
}

function Build([hashtable]$Arguments) {
    $out = Join-Path ([IO.Path]::GetTempPath()) "model-catalog-test-$PID.json"
    & pwsh -NoProfile -File (Join-Path $Root 'model-catalog.ps1') -Saved 'none' @Arguments -Out $out 2>&1 | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "model-catalog.ps1 exited $LASTEXITCODE" }
    $catalog = Get-Content $out -Raw | ConvertFrom-Json
    Remove-Item $out
    $catalog
}

function Pick($Catalog, [string]$Id) {
    $entry = $Catalog.entries | Where-Object id -eq $Id
    if (-not $entry) { return $null }
    [ordered]@{ engine = $entry.engine; modelId = $entry.modelId; context = $entry.context; vision = $entry.vision
        gpus = $entry.gpus; thinking = $entry.thinking; drafter = $entry.drafter; codeOnly = $entry.codeOnly }
}

Write-Host 'Fixtures'
$FxNinfer = @{ NinferScript = (Join-Path $Fixtures 'start-ninfer.ps1'); NinferProfiles = (Join-Path $Fixtures 'ninfer-profiles.json') }
$fx = Build (@{ Presets = (Join-Path $Fixtures 'presets.ini')
    Metadata = (Join-Path $Fixtures 'model-catalog.json'); StrataDir = (Join-Path $Fixtures 'strata') } + $FxNinfer)

Check 'entry order: router, Strata, ninfer' ($fx.entries.id) @('vision-mtp', 'short-dflash', 'gpu1-always', 'half-gpu1',
    'not-in-json', 'budget-zero', 'off-unlimited', 'auto-thinking', 'glimmer-dflash2', 'big-gpu1', 'big', 'blind', 'qwen38-27b',
    'inkling2-mini', 'inkling2-mini-text', 'inkling2-mini-swift', 'inkling2-mini-q8', 'inkling2-mini-tune')
Check 'router: mmproj, mtp, reasoning on' (Pick $fx 'vision-mtp') ([ordered]@{ engine = 'router'; modelId = 'vision-mtp'
    context = 262144; vision = $true; gpus = 'both'; thinking = 'on'; drafter = 'mtp'; codeOnly = $false })
Check 'router: dflash, reasoning off, codeOnly from the JSON' (Pick $fx 'short-dflash') ([ordered]@{ engine = 'router'
    modelId = 'short-dflash'; context = 65536; vision = $false; gpus = 'both'; thinking = 'off'; drafter = 'dflash'; codeOnly = $true })
Check 'router: reasoning-budget 0 is off, whatever reasoning says' ((Pick $fx 'budget-zero').thinking) 'off'
Check 'router: reasoning off wins over an unlimited budget' ((Pick $fx 'off-unlimited').thinking) 'off'
Check 'router: draft-dflash2 is a dflash drafter too' ((Pick $fx 'glimmer-dflash2').drafter) 'dflash'
Check 'router: reasoning auto is on' ((Pick $fx 'auto-thinking').thinking) 'on'
Check 'router: every device line CUDA1 is gpu1; no reasoning key takes the JSON thinking'(Pick $fx 'gpu1-always') ([ordered]@{ engine = 'router'
    modelId = 'gpu1-always'; context = 131072; vision = $false; gpus = 'gpu1'; thinking = 'always'; drafter = $null; codeOnly = $false })
Check 'router: one device line off CUDA1 is both; no reasoning key is none' (Pick $fx 'half-gpu1') ([ordered]@{ engine = 'router'
    modelId = 'half-gpu1'; context = 32768; vision = $false; gpus = 'both'; thinking = 'none'; drafter = $null; codeOnly = $false })
Check 'Strata: model_name is the API id, gpu [0,1] is both, bare --vision is images' (Pick $fx 'big') ([ordered]@{ engine = 'strata'
    modelId = 'big-model'; context = 262144; vision = $true; gpus = 'both'; thinking = 'on'; drafter = $null; codeOnly = $false })
Check 'Strata: gpu 1 is gpu1, --vision with a path is images' (Pick $fx 'big-gpu1') ([ordered]@{ engine = 'strata'
    modelId = 'big-model'; context = 131072; vision = $true; gpus = 'gpu1'; thinking = 'on'; drafter = $null; codeOnly = $false })
Check 'Strata: --vision off is no images' ((Pick $fx 'blind').vision) $false
Check 'Strata: a config without run-*.bat is left out' (Pick $fx 'orphan') $null
Check 'ninfer: one-GPU Inkling' (Pick $fx 'inkling2-mini') ([ordered]@{ engine = 'ninfer'; modelId = 'inkling-2-mini'
    context = 262144; vision = $true; gpus = 'gpu1'; thinking = 'on'; drafter = $null; codeOnly = $false })
Check 'ninfer: "vision": false is a text-only Inkling' (Pick $fx 'inkling2-mini-text') ([ordered]@{ engine = 'ninfer'
    modelId = 'inkling-2-mini-text'; context = 294912; vision = $false; gpus = 'gpu1'; thinking = 'on'; drafter = $null; codeOnly = $false })
Check 'ninfer: two-GPU Inkling' ((Pick $fx 'inkling2-mini-q8').gpus) 'both'
$fxNames = @{}
Get-NinferProfiles (Join-Path $Fixtures 'ninfer-profiles.json') | ForEach-Object { $fxNames[$_.Profile] = $_.Name }
Check 'ninfer: profile names come from the artifact file, fine-tune and quant included' @($fxNames['inkling2-mini'],
    $fxNames['inkling2-mini-swift']) @('Inkling 2 Mini UD-IQ4_XS', 'Swift Inkling 2 Mini IQ4_XS')
Check 'ninfer: a file name it cannot parse gives the label without its GPU words' @($fxNames['inkling2-mini-tune'],
    $fxNames['qwen38-27b']) @('Other tune', 'Qwen3.8-27B')
Check 'ninfer: Qwen3.8-27B, text, GPU 1, 188416' (Pick $fx 'qwen38-27b') ([ordered]@{ engine = 'ninfer'; modelId = 'qwen3.8-27b'
    context = 188416; vision = $false; gpus = 'gpu1'; thinking = 'on'; drafter = $null; codeOnly = $false })
Check 'metadata: description, family and speed carried' (($fx.entries | Where-Object id -eq 'vision-mtp') |
    ForEach-Object { @($_.family, $_.description, $_.speed.code, $_.speed.prose) }) @('fam-a', 'A vision model with MTP.', 57, 50)
Check 'metadata: gpu0Free reaches the entry as MiB and a note; an entry without it has neither key' @(($fx.entries | Where-Object id -eq 'vision-mtp' | ForEach-Object { @($_.gpu0FreeMiB, $_.gpu0FreeNote, $_.gpu0FreeEstimate) }) + @($fx.entries | Where-Object id -eq 'short-dflash' | ForEach-Object { ($_.PSObject.Properties.Name -contains 'gpu0FreeMiB') })) @(2048, 'nvidia-smi after load, 2026-12-14', $true, $false)
Check 'quant: read from the weights file name, without the UD- prefix; null when the name has none' @(
    $fx.entries | Where-Object id -in 'inkling2-mini', 'inkling2-mini-swift', 'inkling2-mini-q8', 'inkling2-mini-tune', 'vision-mtp' |
        ForEach-Object { "$($_.id)=$($_.quant)" }) @('vision-mtp=', 'inkling2-mini=IQ4_XS', 'inkling2-mini-swift=IQ4_XS',
    'inkling2-mini-q8=Q8_K_XL', 'inkling2-mini-tune=')
Check 'noRefusals comes from the JSON row, false without it' @($fx.entries | Where-Object noRefusals | ForEach-Object id) @('short-dflash')
Check 'an id with no metadata row is listed under missing, family = its id' (@($fx.missing) + @(($fx.entries |
    Where-Object id -eq 'not-in-json').family)) @('not-in-json', 'not-in-json')
Check 'families and benchmarks reach the built catalog whole, down to a score and its setting' @(
    $fx.families.'fam-a'.source, $fx.families.'fam-a'.measuredOn, $fx.families.'fam-a'.scores.quiz.value,
    $fx.families.'fam-a'.scores.quiz.setting, $fx.benchmarks.quiz.name, $fx.benchmarks.quiz.higher) @(
    'https://example.test/fam-a', 'Fam A', 71.5, 'no tools', 'Quiz', 'More right.')

$noContextDir = Join-Path ([IO.Path]::GetTempPath()) "model-catalog-test-strata-$PID"
Copy-Item (Join-Path $Fixtures 'strata') $noContextDir -Recurse
Set-Content (Join-Path $noContextDir 'strata-nocontext.json') '{ "model_name": "x", "gpu": 1, "args": ["--gpus", "1"] }'
Set-Content (Join-Path $noContextDir 'run-nocontext.bat') '@echo off'
try {
    $nc = Build (@{ Presets = (Join-Path $Fixtures 'presets.ini')
        Metadata = (Join-Path $Fixtures 'model-catalog.json'); StrataDir = $noContextDir } + $FxNinfer)
    Check 'Strata: a config without --max-context is left out, the rest still listed' (@($nc.entries.id | Where-Object {
        $_ -in 'nocontext', 'big' })) @('big')
}
catch { Check 'Strata: a config without --max-context does not break the build' $_.Exception.Message 'no error' }
finally { Remove-Item $noContextDir -Recurse -Force }

# DeepSeek's engine (strata-dsv41) names its files with its own flags.
$dsDir = Join-Path ([IO.Path]::GetTempPath()) "model-catalog-test-dsv41-$PID"
New-Item -ItemType Directory -Force $dsDir | Out-Null
Set-Content (Join-Path $dsDir 'strata-ds.json') (ConvertTo-Json @{ model_name = 'ds-flash'; tokenizer = 'D:\t'; args = @(
    '--model', 'D:\m\Flash-IQ1_S-00001-of-00005.gguf', '--max-context', '262144', '--parallel', '2', '--gpus', '0,1',
    '--engram', 'D:\m\Flash-Engram-IQ4_NL.gguf', '--dspark-gguf', 'D:\m\dspark.gguf',
    '--mmproj', 'D:\m\mmproj-Q8_0.gguf', '--vision-mode', 'gpu', '--vision-resident') })
Set-Content (Join-Path $dsDir 'run-ds.bat') '@echo off'
try {
    $ds = Get-StrataConfigs $dsDir
    Check 'DeepSeek: context, images from --mmproj, slots from --parallel' @($ds.Context, $ds.Vision, $ds.Slots) @(262144, $true, 2)
    Check 'DeepSeek: the quant comes from the model file alone' @($ds.Weights) @('D:\m\Flash-IQ1_S-00001-of-00005.gguf')
    Check 'DeepSeek: every file its flags name is the size''s' @($ds.Paths) @('D:\m\Flash-IQ1_S-00001-of-00005.gguf',
        'D:\m\Flash-Engram-IQ4_NL.gguf', 'D:\m\dspark.gguf', 'D:\m\mmproj-Q8_0.gguf', 'D:\t')
}
finally { Remove-Item $dsDir -Recurse -Force }

Write-Host 'Files and sizes'
. (Join-Path $Root 'model-files.ps1')
$disk = Join-Path ([IO.Path]::GetTempPath()) "model-catalog-test-files-$PID"
function Put([string]$Rel, [int]$Bytes) {
    $path = Join-Path $disk $Rel
    New-Item -ItemType Directory -Force (Split-Path $path) | Out-Null
    [IO.File]::WriteAllBytes($path, [byte[]]::new($Bytes))
    $path
}
function Fwd([string]$Path) { $Path -replace '\\', '/' }
try {
    $shard1 = Put 'm\x-00001-of-00002.gguf' 1000
    $shard2 = Put 'm\x-00002-of-00002.gguf' 2000
    $shared = Put 'm\mm.gguf' 300
    $blob = Put 'hub\blobs\abc' 4000
    $linked = Join-Path $disk 'm\linked.gguf'
    New-Item -ItemType HardLink -Path $linked -Target $blob | Out-Null
    Put 's\q-00001-of-00002.gguf' 7000 | Out-Null
    $ple = Put 's\q-00002-of-00002.gguf' 500
    Put 's\pack\a.bin' 10 | Out-Null
    Put 's\pack\tokenizer\t.json' 20 | Out-Null
    Put 'strata-root\learned.bin' 40 | Out-Null
    Put 'n\models\ink\ink.ninfer' 600 | Out-Null
    Put 'n\cache\inkling2-mini.pfx' 70 | Out-Null
    Put 'n\models\qwen3_8_27b.ninfer' 800 | Out-Null

    $twin = @($blob, $linked | Sort-Object)
    Check 'file facts: a hardlink twin is one file id with both paths' (@(Get-FileFacts @($blob, $linked)) |
        ForEach-Object { @(($_.Id -eq (Get-FileFacts $blob).Id), $_.Bytes, @($_.Links | Sort-Object)) }) @(
        $true, 4000, $twin, $true, 4000, $twin)
    Check 'file facts: a shard 1 brings its siblings, a missing path is flagged' (@(Get-FileFacts @($shard1, "$disk\m\none.gguf")) |
        ForEach-Object { @($_.Path, $_.Bytes, $_.Missing) }) @($shard1, 1000, $false, $shard2, 2000, $false, "$disk\m\none.gguf", 0, $true)
    $symTarget = Put 'm\real.gguf' 900
    $sym = Join-Path $disk 'm\sym.gguf'
    [IO.File]::CreateSymbolicLink($sym, $symTarget) | Out-Null
    Check 'file facts: a symlink named directly gives its target''s file, with the link among its paths' (@(Get-FileFacts $sym) |
        ForEach-Object { @($_.Path, $_.Bytes, ($_.Id -eq (Get-FileFacts $symTarget).Id), @($_.Links | Sort-Object)) }) @(
        $symTarget, 900, $true, @($sym, $symTarget | Sort-Object))
    $locked = Put 'm\locked.gguf' 800
    $lock = [IO.File]::Open($locked, 'Open', 'Read', 'None')
    try { $lockedFacts = @(Get-FileFacts $locked) | ForEach-Object { @($_.Path, $_.Bytes, [bool]$_.Id) } }
    catch { $lockedFacts = $_.Exception.Message }
    finally { $lock.Dispose() }
    Check 'file facts: a file another program holds without sharing is still sized' $lockedFacts @($locked, 800, $true)

    $presets = Join-Path $disk 'presets.ini'
    Set-Content $presets @"
[sharded]
model = $($shard1 -replace '\\', '/')
mmproj = $($shared -replace '\\', '/')
ctx-size = 8192
[shares]
model = $($linked -replace '\\', '/')
mmproj = $($shared -replace '\\', '/')
ctx-size = 8192
[gone]
model = $disk/m/none.gguf
ctx-size = 8192
"@
    $strataDir = Join-Path $disk 'strata-root\terminal'
    New-Item -ItemType Directory -Force $strataDir | Out-Null
    $cfg = @{ model_name = 'q'; expert_profile_save = 'learned.bin'; tokenizer = "$disk\s\pack\tokenizer"
        args = @('--max-context', '262144', '--pack', "$disk\s\pack", '--native', $ple, '--ple-gguf', $ple) }
    Set-Content (Join-Path $strataDir 'strata-q.json') ($cfg | ConvertTo-Json)
    Set-Content (Join-Path $strataDir 'run-q.bat') '@echo off'
    $ninferScript = Join-Path $disk 'start-ninfer.ps1'
    Set-Content $ninferScript @"
`$NinferDir = '$disk\n'
"@
    $ninferProfiles = Join-Path $disk 'ninfer-profiles.json'
    Set-Content $ninferProfiles (@{ profiles = [ordered]@{
        'inkling2-mini'      = @{ modelId = 'inkling-2-mini'; build = 'all'; file = 'models\ink\ink.ninfer'; context = 262144; gpus = '' }
        'inkling2-mini-2gpu' = @{ modelId = 'inkling-2-mini-2gpu'; build = 'all'; file = 'models\ink\ink.ninfer'; context = 786432; gpus = 'x' }
        'qwen38-27b'         = @{ modelId = 'qwen3.8-27b'; build = 'all'; file = 'models\qwen3_8_27b.ninfer'; context = 188416; gpus = '' }
    } } | ConvertTo-Json -Depth 4)
    $sz = Build @{ Presets = $presets; NinferScript = $ninferScript; NinferProfiles = $ninferProfiles; Metadata = (Join-Path $Fixtures 'model-catalog.json'); StrataDir = $strataDir }
    function Sizes([string]$Id) { $sz.entries | Where-Object id -eq $Id | ForEach-Object { @($_.location, $_.bytes, $_.freeBytes) } }
    Check 'router: shards and mmproj counted; the mmproj another preset uses is not freed' (Sizes 'sharded') @("$disk\m", 3300, 3000)
    Check 'router: a hardlinked model counts once, with every link listed' ($sz.entries | Where-Object id -eq 'shares' |
        ForEach-Object { @($_.bytes, $_.freeBytes, @($_.files[0].links | Sort-Object), @($_.files[1].sharedWith)) }) @(
        4300, 4000, $twin, @('sharded'))
    Check 'router: a missing model file is listed as missing and sized 0' ($sz.entries | Where-Object id -eq 'gone' |
        ForEach-Object { @($_.bytes, $_.files[0].path, $_.files[0].missing) }) @(0, "$disk\m\none.gguf", $true)
    Check 'Strata: pack, shard 2 (not shard 1), tokenizer and the saved profile, each once' (Sizes 'q') @("$disk\s", 570, 570)
    Check 'ninfer: the artifact and its cache file; two profiles on one file free only the cache' (@(Sizes 'inkling2-mini') +
        @(Sizes 'inkling2-mini-2gpu')) @("$disk\n\models\ink", 670, 70, "$disk\n\models\ink", 600, 0)
    Check 'ninfer: Qwen3.8-27B is run.bat''s file under models' (Sizes 'qwen38-27b') @("$disk\n\models", 800, 800)

    Write-Host 'Files no model uses'
    $MiB2 = 2MB
    # models\llm: a used repo folder that also holds a stale file and a readme, its hub folder (one file id with the
    # used model), an unused repo folder, an unused hub folder with a snapshot link, and what is not a repo folder.
    $usedBlob = Put 'llm\hub\models--pub--used\blobs\h' 100
    $usedModel = Join-Path $disk 'llm\pub\used\u.gguf'
    New-Item -ItemType Directory -Force (Split-Path $usedModel) | Out-Null
    New-Item -ItemType HardLink -Path $usedModel -Target $usedBlob | Out-Null
    Put 'llm\pub\used\stale.gguf' $MiB2 | Out-Null
    Put 'llm\pub\used\README.md' 30 | Out-Null
    Put 'llm\pub\old\o.gguf' 1000 | Out-Null
    Put 'llm\hub\models--pub--gone\blobs\g' 50 | Out-Null
    $goneSnap = Join-Path $disk 'llm\hub\models--pub--gone\snapshots\r\g.gguf'
    New-Item -ItemType Directory -Force (Split-Path $goneSnap) | Out-Null
    [IO.File]::CreateSymbolicLink($goneSnap, '..\..\blobs\g') | Out-Null
    # An unused hub blob hardlinked into an unused repo folder: two rows, one file.
    $twinBlob = Put 'llm\hub\models--pub--twin\blobs\t' 70
    $twinFile = Join-Path $disk 'llm\pub\twin\t.gguf'
    New-Item -ItemType Directory -Force (Split-Path $twinFile) | Out-Null
    New-Item -ItemType HardLink -Path $twinFile -Target $twinBlob | Out-Null
    Put 'llm\xet\cas\chunk' $MiB2 | Out-Null
    Put 'llm\notes.md' 10 | Out-Null
    # Strata-data: mtp is setup's store (it rebuilds rt from the rest and fetches what is missing), so none of it is
    # listed; an unused model folder; an unused mmproj with its 0-byte marker.
    Put 'sd\mtp\rt\r.bin' 0 | Out-Null
    Put 'sd\mtp\tensors\t.bin' 10 | Out-Null
    Put 'sd\mtp\mtp-q2_0.gguf' $MiB2 | Out-Null
    Put 'sd\models\unused-m\x.gguf' 30 | Out-Null
    Put 'sd\models\mm.gguf' $MiB2 | Out-Null
    Put 'sd\models\mm.gguf.done' 0 | Out-Null
    # ninfer: the build in use, an old build, a download folder, an unused artifact folder and file, an orphan cache.
    Put 'n\ninfer-ink\ninfer-serve.exe' 5 | Out-Null
    Put 'n\ninfer-older\ninfer-serve.exe' 5 | Out-Null
    Put 'n\_download\z.zip' 6 | Out-Null
    Put 'n\models\old-art\a.ninfer' 9 | Out-Null
    Put 'n\models\stale.ninfer' $MiB2 | Out-Null
    Put 'n\cache\gone.pfx' $MiB2 | Out-Null
    # Inkling's drafter, loaded from beside the --native file with no flag naming it.
    Put 'sd\models\ink\m.strata' 40 | Out-Null
    Put 'sd\models\ink\dflash2.safetensors' $MiB2 | Out-Null
    Put 'sd\models\ink\tokenizer.json' $MiB2 | Out-Null
    Put 'sd\models\ink\Inkling-v1.strata' $MiB2 | Out-Null
    # Like Qwen4: the config names shard 2 alone; setup counts shard 1 as part of the install.
    Put 'sd\models\ink\p-00001-of-00002.gguf' $MiB2 | Out-Null
    Put 'sd\models\ink\p-00002-of-00002.gguf' 10 | Out-Null
    Set-Content (Join-Path $strataDir 'strata-ink.json') (@{ model_name = 'ink'
        args = @('--max-context', '262144', '--native', "$disk\sd\models\ink\m.strata",
            '--ple-gguf', "$disk\sd\models\ink\p-00002-of-00002.gguf") } | ConvertTo-Json)
    Set-Content (Join-Path $strataDir 'run-ink.bat') '@echo off'
    # A shard set from the hub: a preset runs shard 2 alone; shard 1's hub blob is named by its hash, and only its
    # repo-folder link carries the shard name.
    $setBlob1 = Put 'llm\hub\models--pub--set\blobs\s1' $MiB2
    $setBlob2 = Put 'llm\hub\models--pub--set\blobs\s2' 10
    $set1 = Join-Path $disk 'llm\pub\set\x-00001-of-00002.gguf'
    $set2 = Join-Path $disk 'llm\pub\set\x-00002-of-00002.gguf'
    New-Item -ItemType Directory -Force (Split-Path $set1) | Out-Null
    New-Item -ItemType HardLink -Path $set1 -Target $setBlob1 | Out-Null
    New-Item -ItemType HardLink -Path $set2 -Target $setBlob2 | Out-Null

    Add-Content $presets "[usedllm]`nmodel = $(Fwd $usedModel)`nctx-size = 8192"
    Add-Content $presets "[setllm]`nmodel = $(Fwd $set2)`nctx-size = 8192"
    $cfg.args += @('--mtp', "$disk\sd\mtp\rt")
    Set-Content (Join-Path $strataDir 'strata-q.json') ($cfg | ConvertTo-Json)
    Set-Content $ninferScript @"
`$NinferDir = '$disk\n'
`$InklingBuild = 'ninfer-ink'
"@
    $un = Build @{ Presets = $presets; NinferScript = $ninferScript; NinferProfiles = $ninferProfiles
        Metadata = (Join-Path $Fixtures 'model-catalog.json'); StrataDir = $strataDir; ModelsDir = "$disk\llm"; StrataDataDir = "$disk\sd" }
    $llmNote = 'LM Studio or another app may use it.'
    $sdNote = 'In no Strata config; Strata setup may download it again.'
    $buildNote = 'Old ninfer build or download.'
    $artNote = 'No ninfer profile uses it.'
    $cacheNote = 'Context cache of a removed profile.'
    # One "path|bytes|folder|note" string per row, in path order.
    $expected = @(
        "$disk\llm\hub\models--pub--gone|50|True|$llmNote"
        "$disk\llm\hub\models--pub--twin|70|True|$llmNote"
        "$disk\llm\pub\old|1000|True|$llmNote"
        "$disk\llm\pub\twin|70|True|$llmNote"
        "$disk\llm\pub\used\stale.gguf|$MiB2|False|$llmNote"
        "$disk\n\_download|6|True|$buildNote"
        "$disk\n\cache\gone.pfx|$MiB2|False|$cacheNote"
        "$disk\n\models\old-art|9|True|$artNote"
        "$disk\n\models\stale.ninfer|$MiB2|False|$artNote"
        "$disk\n\ninfer-older|5|True|$buildNote"
        "$disk\sd\models\ink\Inkling-v1.strata|$MiB2|False|$sdNote"
        "$disk\sd\models\mm.gguf|$MiB2|False|$sdNote"
        "$disk\sd\models\unused-m|30|True|$sdNote"
    ) | Sort-Object
    Check 'unused: whole folders and the big unused files of used folders, each with bytes and a note; nothing in use, no build in use, no xet, no loose file, no file under 1 MiB, nothing under mtp, no shard of a set in use' (
        @($un.unused | ForEach-Object { "$($_.path)|$($_.bytes)|$($_.folder)|$($_.note)" } | Sort-Object)) @($expected)
    Check 'unused: the total counts a file listed in two rows once' $un.unusedBytes (50 + 70 + 1000 + 6 + 9 + 5 + 30 + 5 * $MiB2)
    Check 'unused: a used model''s caches are not unused but listed under caches, with their profile' (
        @($un.caches | ForEach-Object { , @($_.profile, $_.path, $_.bytes) })) @(, @('inkling2-mini', "$disk\n\cache\inkling2-mini.pfx", 70))
    $sz = $un
    # strata-side: weights whose names give no quant, beside sidecars whose names do.
    Set-Content (Join-Path $strataDir 'strata-side.json') (@{ model_name = 'side'; vision = @{ mmproj = "$disk\s\mmproj-Q8_0.gguf" }
        args = @('--max-context', '262144', '--native', "$disk\s\trunk40.gguf", '--mtp', "$disk\s\mtp-Q4_K_M.gguf") } | ConvertTo-Json)
    Set-Content (Join-Path $strataDir 'run-side.bat') '@echo off'
    $sidecarQuant = (Build @{ Presets = $presets; NinferScript = $ninferScript; NinferProfiles = $ninferProfiles
        Metadata = (Join-Path $Fixtures 'model-catalog.json'); StrataDir = $strataDir }).entries | Where-Object id -eq 'side' | ForEach-Object quant
    Check 'unused: the sizes of entries are unchanged by the scan' (@(Sizes 'inkling2-mini') + @(Sizes 'q')) @(
        "$disk\n\models\ink", 670, 70, "$disk\s", 570, 570)
    Check 'Strata: the drafter and tokenizer beside the --native file are the entry''s' (Sizes 'ink') @(
        "$disk\sd\models\ink", (50 + 2 * $MiB2), (50 + 2 * $MiB2))
}
finally { Remove-Item $disk -Recurse -Force }

Check 'Get-QuantName: BF16 and F16 count; a name with no quant gives none' @('m\A-BF16-00001-of-00002.gguf', 'A-F16.gguf', 'A-UD-Q6_K_XL.gguf', 'trunk40.gguf' |
    ForEach-Object { "$(Get-QuantName $_)" }) @('BF16', 'F16', 'Q6_K_XL', '')
Check 'quant: a Strata entry never takes its picture reader''s or drafter''s' $sidecarQuant $null

Check 'GPU 1 alone is "gpu": 1 and nothing else' (@('{"gpu":1}', '{"gpu":[1]}', '{"gpu":[0,1]}', '{"gpu":"1"}', '{}') |
    ForEach-Object { Test-StrataGpu1 ($_ | ConvertFrom-Json) }) @($true, $false, $false, $false, $false)

Write-Host 'Real files'
$timer = [Diagnostics.Stopwatch]::StartNew()
$real = Build @{}
Check 'the real build, sizes included, stays under the tray''s 30 s timeout' ($timer.Elapsed.TotalSeconds -lt 30) $true
Write-Host "        real build: $([math]::Round($timer.Elapsed.TotalSeconds, 1)) s"
$swift = $real.entries | Where-Object id -eq 'swift-iq3_s'
$swiftShards = (Get-ChildItem 'F:\AI\Strata-data\models\swift-IQ3_S\*.gguf' | Measure-Object Length -Sum).Sum
Check 'swift-iq3_s: its folder, and a size no smaller than its two shards' @($swift.location, ($swift.bytes -ge $swiftShards)) @(
    'F:\AI\Strata-data\models\swift-IQ3_S', $true)
Check 'qwen3.8-27b: 262144 with images, both GPUs' ((Pick $real 'qwen3.8-27b') | ForEach-Object { @($_.context, $_.vision, $_.gpus) }) @(262144, $true, 'both')
Check 'qwen3-coder-30b: 262144, text, both GPUs' ((Pick $real 'qwen3-coder-30b') | ForEach-Object { @($_.context, $_.vision, $_.gpus) }) @(262144, $false, 'both')
Check 'muse-glimmer-1.5-q4: always reasons, dflash, 327680 on GPU 1' ((Pick $real 'muse-glimmer-1.5-q4') | ForEach-Object { @($_.thinking, $_.drafter, $_.context, $_.vision, $_.gpus) }) @('always', 'dflash', 327680, $true, 'gpu1')
Check 'muse-glimmer-1.5-q5: the same at 262144 on GPU 1' ((Pick $real 'muse-glimmer-1.5-q5') | ForEach-Object { @($_.thinking, $_.drafter, $_.context, $_.vision, $_.gpus) }) @('always', 'dflash', 262144, $true, 'gpu1')
Check 'muse-glimmer-1.5-q8: the same at 524288 on both GPUs' ((Pick $real 'muse-glimmer-1.5-q8') | ForEach-Object { @($_.thinking, $_.drafter, $_.context, $_.vision, $_.gpus) }) @('always', 'dflash', 524288, $true, 'both')
Check 'Strata swift-iq3_s: 262144 with images' ((Pick $real 'swift-iq3_s') | ForEach-Object { @($_.modelId, $_.context, $_.vision) }) @('swift-1.5-iq3_s', 262144, $true)
Check 'ninfer inkling2-mini-swift: 360448 with images, GPU 1' ((Pick $real 'inkling2-mini-swift') | ForEach-Object { @($_.modelId, $_.context, $_.vision, $_.gpus) }) @('inkling-2-mini-swift', 360448, $true, 'gpu1')
# The command lines measured in README § Inkling 2 Mini and § The `rk8v4` cache.
function NinferCommand([string]$Name) { & (Join-Path $Root 'start-ninfer.ps1') -Model $Name -WhatIf }
$allServer = 'F:\AI\ninfer-3090\' + (Get-ScriptVariable (Join-Path $Root 'start-ninfer.ps1') 'InklingBuild') + '\ninfer-serve.exe'
$swiftCommand = NinferCommand 'inkling2-mini-swift'
Check 'start-ninfer.ps1 with no -Model starts the first profile, Swift Inkling, on the installed build' @(
    ((& (Join-Path $Root 'start-ninfer.ps1') -WhatIf) -eq $swiftCommand),
    $swiftCommand.Contains("`"$allServer`" `"F:\AI\ninfer-3090\models\swift-inkling2-iq4xs\"),
    $swiftCommand.Contains(' --model-id inkling-2-mini-swift ')) @($true, $true, $true)
Check 'inkling2-mini-swift: rk8v4 at 360448, images, effort max and the 20 GiB host cache' @(
    $swiftCommand.Contains(' --max-context 360448 --vision --structured-output '), $swiftCommand.Contains(' --kv-dtype rk8v4 '),
    $swiftCommand.Contains(' --default-reasoning-effort max '), $swiftCommand.Contains(' --host-cache-mib 20480 ')) @($true, $true, $true, $true)
# ukisai's card: temperature 1.0, top_p 0.95, top_k 20, min_p 0. ninfer's own default for Inkling is top_p 1, top_k 64.
Check 'inkling2-mini-swift: samples as its model card says' $swiftCommand.Contains(' --temperature 1.0 --top-p 0.95 --top-k 20 --min-p 0 ') $true
# An A/B start of another build must not overwrite or fail to restore the installed build's context cache.
$abCommand = & (Join-Path $Root 'start-ninfer.ps1') -Model 'inkling2-mini-swift' -Saved '' -Build (Get-ScriptVariable (Join-Path $Root 'start-ninfer.ps1') 'InklingBuild') -WhatIf
Check 'the installed build saves its context cache; a -Build start leaves it alone' @(
    $swiftCommand.Contains(' --prefix-cache-file "F:\AI\ninfer-3090\cache\inkling2-mini-swift.pfx" '), $abCommand.Contains('--prefix-cache-file')) @($true, $false)
$ninferFiles = (Get-NinferProfiles (Join-Path $Root 'ninfer-profiles.json')).File
Check 'ninfer-profiles.json names files' ($ninferFiles.Count -gt 0) $true
Check 'every .ninfer file ninfer-profiles.json names is on disk' @($ninferFiles | Where-Object { -not (Test-Path (Join-Path 'F:\AI\ninfer-3090' $_)) }) @()
# Strata's Qwen4 runs trunk40.gguf, so its quant comes from shard 2; a drafter's quant (Q4_K_M here) is never the model's.
Check 'real quants: a router preset, its DFlash lane, a Strata shard pair, a Strata trunk file, a ninfer artifact' @(
    foreach ($id in 'qwen3.8-27b', 'swift-qwen3.8-27b-dflash2', 'swift-iq3_s', 'qwen4-35b-a3b-custom-ud-q8-k-xl', 'inkling2-mini-swift') {
        ($real.entries | Where-Object id -eq $id).quant }) @('Q5_K_XL', 'Q5_K_M', 'IQ3_S', 'Q8_K_XL', 'IQ4_XS')
# An entry whose quant the page cannot rank would vanish as soon as the quant filter is used.
$pageUrl = ([uri](Join-Path $Root 'web\model-finder.js')).AbsoluteUri
$unranked = & node --input-type=module -e "import { quantRank } from '$pageUrl'; console.log(process.argv.slice(1).filter(q => quantRank(q.split('=')[1]) === null).join(' '))" @(
    $real.entries | ForEach-Object { "$($_.id)=$($_.quant)" })
Check 'every real entry has a quant the page can rank' "$LASTEXITCODE $unranked" '0 '
Check 'every real entry has a model-catalog.json row' (@($real.missing)) @()
# The tag is written by hand, so a lane whose file names say it refuses nothing must not slip in without it.
$unrestrictedName = 'uncensor|ablitera|heretic|decensor'
Check 'the pattern catches publishers'' names for such models' @('A-Uncensored-GGUF', 'B-abliterated', 'C-Heretic', 'D-decensored' |
    Where-Object { $_ -notmatch $unrestrictedName }) @()
$unrestricted = @($real.entries | Where-Object { ($_.files.path -join ' ') -match $unrestrictedName })
Check 'every real entry whose file names say uncensored, abliterated or heretic is tagged noRefusals' @($unrestricted |
    Where-Object { -not $_.noRefusals } | ForEach-Object id) @()

if ($script:Failures) { Write-Host "$script:Failures check(s) failed."; exit 1 }
Write-Host 'All catalog checks passed.'
