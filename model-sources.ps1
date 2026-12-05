# Dot-sourced by sync-opencode.ps1 and model-catalog.ps1: reads the models each engine starts from the files that
# define them, so every list built from them agrees with what runs.
#   Get-RouterPresets <presets.ini>       ordered id -> @{ flag = value } per preset section ([*] left out)
#   Get-StrataConfigs <StrataDir>         one row per strata-<size>.json that has a run-<size>.bat (what
#                                         start-strata.ps1 -Model <size> accepts), in file-name order
#   Get-NinferProfiles <start-ninfer.ps1> one row per $Inkling profile; $NinferQwen is the run.bat Qwen profile
#   Get-RouterPaths <preset>              the model files a router preset names, its weights first
#   Get-NinferDir <start-ninfer.ps1>      the folder its File paths are relative to
# Strata and ninfer rows carry Paths (weights first) and Extras (files counted only when they exist). Nothing here
# reads the model files: sizes are model-files.ps1's.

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

function Get-RouterPaths($Preset) {
    @($Preset['model'], $Preset['mmproj'], $Preset['spec-draft-model']) | Where-Object { $_ }
}

# The args flags and config keys that name model files or folders. vision.model repeats --native, and
# custom_source is the folder a custom build was made from, not a file it runs.
$StrataPathFlags = '--native', '--pack', '--ple-gguf', '--native-dense-gguf', '--mtp', '--expert-profile'

function Get-StrataConfigs([string]$StrataDir) {
    foreach ($file in Get-ChildItem (Join-Path $StrataDir 'strata-*.json') | Sort-Object Name) {
        $size = $file.BaseName -replace '^strata-', ''
        if (-not (Test-Path (Join-Path $StrataDir "run-$size.bat"))) { continue }
        $cfg = Get-Content $file -Raw | ConvertFrom-Json
        $args_ = @($cfg.args)
        $at = [array]::IndexOf($args_, '--max-context')
        if ($at -lt 0) { Write-Warning "$($file.Name) has no --max-context; left out."; continue }
        $vision = [array]::IndexOf($args_, '--vision')
        $paths = foreach ($flag in $StrataPathFlags) {
            $flagAt = [array]::IndexOf($args_, $flag)
            if ($flagAt -ge 0) { $args_[$flagAt + 1] }
        }
        $paths = @($paths) + @($cfg.vision.mmproj, $cfg.qwen4_mtp, $cfg.tokenizer)
        # Inkling's --vision names its picture-reader file; Qwen's is bare or "off".
        if ($vision -ge 0 -and "$($args_[$vision + 1])" -match '^[A-Za-z]:\\') { $paths += $args_[$vision + 1] }
        [pscustomobject]@{
            Size      = $size
            ModelName = $cfg.model_name
            Context   = [int]$args_[$at + 1]
            # --vision takes an optional value: a path or "off".
            Vision    = $vision -ge 0 -and $args_[$vision + 1] -ne 'off'
            Gpu1      = $cfg.gpu -is [long] -and $cfg.gpu -eq 1
            Paths     = @($paths | Where-Object { $_ })
            # The run-*.bat files cd to the clone's root, so a relative save path lands there.
            Extras    = @($cfg.expert_profile_save | Where-Object { $_ } |
                ForEach-Object { [IO.Path]::Combine((Split-Path $StrataDir), $_) })
        }
    }
}

# ninfer-3090's run.bat Qwen3.8-27B profile; 188416 is its NINFER_SPEC=dflash2 maximum context. Its file is run.bat's
# ARTIFACT under the NINFER_MODEL_DIR start-ninfer.ps1 sets.
$NinferQwen = [pscustomobject]@{ Profile = 'qwen38-27b'; Id = 'qwen3.8-27b'; Context = 188416; Gpu1 = $true; Vision = $false
    File = 'models\qwen3_8_27b.ninfer' }

function Get-NinferDir([string]$ScriptPath) {
    $m = [regex]::Match((Get-Content $ScriptPath -Raw), "(?m)^\`$NinferDir\s*=\s*'([^']+)'")
    if (-not $m.Success) { throw "No `$NinferDir line in $ScriptPath." }
    $m.Groups[1].Value
}

function Get-NinferProfiles([string]$ScriptPath) {
    $text = Get-Content $ScriptPath -Raw
    $names = @{}
    $files = @{}
    [regex]::Matches($text, "(?m)^\`$(\w+)\s*=\s*'(models\\[^']+)'") | ForEach-Object { $files[$_.Groups[1].Value] = $_.Groups[2].Value }
    [regex]::Matches($text, '(?m)^\$(\w+)\s*=\s*''models\\[^\\]+\\((?:Swift-)?Inkling-2-Mini)-([\w-]+?)-ninfer') |
        ForEach-Object { $names[$_.Groups[1].Value] = ($_.Groups[2].Value -replace '-', ' ') + ' ' + $_.Groups[3].Value }
    # Each row's keys are read from its body, in any order; start-ninfer.ps1 drops --vision only for Vision = $false.
    $rows = foreach ($m in [regex]::Matches($text, "(?m)^\s*'(inkling2-[\w-]+)'\s*=\s*@\{([^}]*)\}")) {
        $body = $m.Groups[2].Value
        $fileVar = [regex]::Match($body, 'File\s*=\s*\$(\w+)').Groups[1].Value
        [pscustomobject]@{
            Profile = $m.Groups[1].Value
            # The model id is the profile name with dashes, as start-ninfer.ps1 passes it.
            Id      = $m.Groups[1].Value -replace '^inkling2', 'inkling-2'
            Context = [int]([regex]::Match($body, 'Context\s*=\s*(\d+)').Groups[1].Value)
            Gpu1    = $body -match "Gpus\s*=\s*''"
            Vision  = $body -notmatch 'Vision\s*=\s*\$false'
            Name    = $names[$fileVar] ?? $m.Groups[1].Value
            File    = $files[$fileVar]
        }
    }
    if (-not $rows) { throw "No Inkling profiles found in $ScriptPath; its `$Inkling table changed shape." }
    $rows
}
