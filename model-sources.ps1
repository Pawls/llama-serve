# Dot-sourced by sync-opencode.ps1 and model-catalog.ps1: reads the models each engine starts from the files that
# define them, so every list built from them agrees with what runs.
#   Get-RouterPresets <presets.ini>       ordered id -> @{ flag = value } per preset section ([*] left out)
#   Get-RouterModels <presets.ini>        the same with [*]'s values under each preset's own
#   Get-RouterEfforts <preset>            the thinking levels its chat template takes
#   Get-RouterContext <preset>            the context one conversation gets
#   Get-StrataConfigs <StrataDir>         one row per strata-<size>.json that has a run-<size>.bat (what
#                                         start-strata.ps1 -Model <size> accepts), in file-name order
#   Get-NinferProfiles <ninfer-profiles.json> one row per profile, the default first
#   Get-RouterPaths <preset>              the model files a router preset names, its weights first
#   Get-NinferDir <start-ninfer.ps1>      the folder the profiles' File paths are relative to
#   Get-QuantName <paths>                 the quant the first weights file name that has one gives, or $null
# Get-StrataConfigs and Get-NinferProfiles take a load-settings.saved.json second and then give the saved context, images
# and slots; Model is the launch definition without them (load-settings.ps1, dot-sourced at the end).
# Strata rows carry Paths (weights first), Weights (the model's own files among them) and Extras (files counted only
# when they exist). Nothing here reads the model files: sizes are model-files.ps1's.

function Get-KeyValueSections([string]$Path) {
    $sections = [ordered]@{}
    $current = $null
    foreach ($line in Get-Content $Path) {
        if ($line -match '^\[(.+)\]\s*$') { $current = $sections[$Matches[1]] = @{} }
        elseif ($current -and $line -match '^([\w-]+)\s*=\s*(.*?)\s*$') { $current[$Matches[1]] = $Matches[2] }
    }
    $sections
}

function Get-RouterPresets([string]$Path) {
    $sections = Get-KeyValueSections $Path
    $sections.Remove('*')
    $sections
}

function Get-RouterModels([string]$Path) {
    $sections = Get-KeyValueSections $Path
    $shared = $sections['*'] ?? @{}
    $sections.Remove('*')
    $models = [ordered]@{}
    foreach ($id in $sections.Keys) {
        $models[$id] = $shared.Clone()
        foreach ($key in $sections[$id].Keys) { $models[$id][$key] = $sections[$id][$key] }
    }
    $models
}

# Each chat template raises an error on a level it does not know, so the lists differ. None: the preset sets no level.
function Get-RouterEfforts($Preset) {
    if ([IO.Path]::GetFileName($Preset['model']) -match 'Muse-Glimmer-1[.]5') { return 'low', 'medium', 'high', 'xhigh' }
    if ($Preset['reasoning'] -eq 'off' -or [string]$Preset['chat-template-kwargs'] -notmatch 'reasoning_effort') { return }
    'low', 'medium', 'xhigh'
}

# llama-server divides ctx-size among its slots.
function Get-RouterContext($Preset) { [math]::Floor([int]$Preset['ctx-size'] / [math]::Max(1, [int]$Preset['parallel'])) }

function Get-RouterPaths($Preset) {
    @($Preset['model'], $Preset['mmproj'], $Preset['spec-draft-model']) | Where-Object { $_ }
}

# Pass weights files only: a drafter's name carries its own quant. The UD- prefix (Unsloth's dynamic mix) is dropped, as
# publishers write Q8_K_XL both with and without it.
function Get-QuantName([string[]]$Paths) {
    foreach ($path in $Paths) {
        if ([IO.Path]::GetFileName($path) -cmatch '(?<![A-Za-z0-9])(?:I?Q\d(?:_[A-Z0-9]+)+|BF16|F16)(?![A-Za-z0-9])') { return $Matches[0] }
    }
}

# The args flags and config keys that name model files or folders. vision.model repeats --native, and
# custom_source is the folder a custom build was made from, not a file it runs.
$StrataPathFlags = '--native', '--model', '--pack', '--ple-gguf', '--native-dense-gguf', '--mtp', '--expert-profile',
    '--engram', '--dspark-gguf', '--mmproj'

# Files the engine reads from beside the --native file with no flag naming them: Inkling's DFlash 2 drafter (Strata's
# docs\MODELS.md) and the model's tokenizer and config. They count as that size's, so the unused list never offers them.
$StrataCompanions = 'dflash2.safetensors', 'tokenizer.json', 'config.json', 'chat_template.jinja'

# "gpu": 1 (a bare number) is GPU 1 alone, as the tray's StrataSize.BothGpus reads it; a list such as [1] or [0, 1]
# is not. start-strata.ps1 lets such a config run while GPU 0 is reserved.
function Test-StrataGpu1($Config) { $Config.gpu -is [long] -and $Config.gpu -eq 1 }

function Get-StrataConfigs([string]$StrataDir, [string]$Saved) {
    foreach ($file in Get-ChildItem (Join-Path $StrataDir 'strata-*.json') | Sort-Object Name) {
        $size = $file.BaseName -replace '^strata-', ''
        if (-not (Test-Path (Join-Path $StrataDir "run-$size.bat"))) { continue }
        $builtIn = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
        $cfg = Get-Content $file -Raw | ConvertFrom-Json -AsHashtable
        Set-LoadSettings 'strata' $cfg (Get-SavedSettings 'strata' $size $builtIn $Saved)
        $args_ = @($cfg.args)
        $at = [array]::IndexOf($args_, '--max-context')
        if ($at -lt 0) { Write-Warning "$($file.Name) has no --max-context; left out."; continue }
        $vision = [array]::IndexOf($args_, '--vision')
        $batch = [array]::IndexOf($args_, '--batch')
        if ($batch -lt 0) { $batch = [array]::IndexOf($args_, '--slots') }   # the engine's other spelling of it
        if ($batch -lt 0) { $batch = [array]::IndexOf($args_, '--parallel') }   # DeepSeek's engine
        $slots = if ($batch -lt 0) { 1 } else { $args_[$batch + 1] -as [int] }
        if (-not $slots) {
            Write-Warning "$($file.Name): slot count '$($args_[$batch + 1])' is not a number; counted as 1."
            $slots = 1
        }
        $byFlag = @{}
        $paths = foreach ($flag in $StrataPathFlags) {
            $flagAt = [array]::IndexOf($args_, $flag)
            if ($flagAt -lt 0) { continue }
            $byFlag[$flag] = $args_[$flagAt + 1]
            $byFlag[$flag]
        }
        $weights = $byFlag['--native', '--model', '--ple-gguf', '--native-dense-gguf']
        $paths = @($paths) + @($cfg.vision.mmproj, $cfg.qwen4_mtp, $cfg.tokenizer)
        # Inkling's --vision names its picture-reader file; Qwen's is bare or "off".
        if ($vision -ge 0 -and "$($args_[$vision + 1])" -match '^[A-Za-z]:\\') { $paths += $args_[$vision + 1] }
        $native = [array]::IndexOf($args_, '--native')
        $companions = if ($native -ge 0) { $StrataCompanions | ForEach-Object { Join-Path (Split-Path $args_[$native + 1]) $_ } }
        [pscustomobject]@{
            Size      = $size
            Model     = $builtIn
            ModelName = $cfg.model_name
            Context   = [int]$args_[$at + 1]
            # --vision takes an optional value: a path or "off".
            # DeepSeek's engine takes its picture reader as --mmproj and has --vision only to turn it off.
            Vision    = if ($vision -ge 0) { $args_[$vision + 1] -ne 'off' } else { $byFlag.ContainsKey('--mmproj') }
            Gpu1      = Test-StrataGpu1 $cfg
            # Requests the size answers at once; --max-context is per slot.
            Slots     = $slots
            Paths     = @($paths | Where-Object { $_ })
            Weights   = @($weights | Where-Object { $_ })
            # The run-*.bat files cd to the clone's root, so a relative save path lands there.
            Extras    = @(@($cfg.expert_profile_save | Where-Object { $_ } |
                ForEach-Object { [IO.Path]::Combine((Split-Path $StrataDir), $_) }) + @($companions))
        }
    }
}

function Get-NinferDir([string]$ScriptPath) {
    $dir = Get-ScriptVariable $ScriptPath 'NinferDir'
    if (-not $dir) { throw "No `$NinferDir line in $ScriptPath." }
    $dir
}

# The build folder start-ninfer.ps1 runs ($InklingBuild); a missing line gives none.
function Get-NinferBuilds([string]$ScriptPath) {
    @(Get-ScriptVariable $ScriptPath 'InklingBuild')
}

# A `$Name = '<value>'` line at the start of a line, or $null.
function Get-ScriptVariable([string]$ScriptPath, [string]$Name) {
    $m = [regex]::Match((Get-Content $ScriptPath -Raw), "(?m)^\`$$Name\s*=\s*'([^']+)'")
    if ($m.Success) { $m.Groups[1].Value }
}

# Name is for opencode: an Inkling artifact's file name gives the model and quant ("Inkling 2 Mini UD-IQ4_XS");
# any other profile takes its menu label without the GPU words.
function Get-NinferProfiles([string]$Path, [string]$Saved) {
    $profiles = (Get-Content $Path -Raw | ConvertFrom-Json -AsHashtable).profiles
    if (-not $profiles.Count) { throw "No profiles in $Path." }
    foreach ($key in $profiles.Keys) {
        $builtIn = $profiles[$key]
        $p = $builtIn.Clone()
        Set-LoadSettings 'ninfer' $p (Get-SavedSettings 'ninfer' $key $builtIn $Saved)
        $artifact = [regex]::Match($p.file, '^models\\[^\\]+\\((?:Swift-)?Inkling-2-Mini)-([\w-]+?)-ninfer')
        [pscustomobject]@{
            Profile = $key
            Model   = $builtIn
            Id      = $p.modelId
            Context = [int]$p.context
            Gpu1    = -not $p.gpus
            Vision  = $p.vision -ne $false
            Name    = if ($artifact.Success) { ($artifact.Groups[1].Value -replace '-', ' ') + ' ' + $artifact.Groups[2].Value }
                      else { $p.label -replace ' on (GPU 1|both GPUs)$', '' }
            File    = $p.file
        }
    }
}

. (Join-Path $PSScriptRoot 'load-settings.ps1')
