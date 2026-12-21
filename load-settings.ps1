# Dot-sourced by model-sources.ps1: the settings one load may change (load-settings.json) and how they reach each engine.
# A model is its launch definition as a hashtable: a presets.ini section (Get-RouterModels), a strata-<size>.json or a ninfer profile.
#   Get-ModelSettings <engine> <model>             the settings that apply to it, each with its built-in value
#   Confirm-LoadSettings <engine> <model> <set>    the values that differ from the built-in ones; throws on a bad one
#   Set-LoadSettings <engine> <model> <set>        writes confirmed values into the model (in memory)
#   Get-SavedSettings <engine> <id> <model> <file> a model's saved changes (load-settings.saved.json)
#   Get-ActiveSettings ... -Settings <file>        the one-load file's changes when one is given, else the saved ones
#   New-StrataRun, Write-RunningRecord             what start-strata.ps1 runs, and what the tray reads back
# A one-load file ({engine, id, settings}) is the whole set of differences, so it replaces the saved set.
# README § Changing a model's settings.

$LoadSettingFields = (Get-Content (Join-Path $PSScriptRoot 'load-settings.json') -Raw | ConvertFrom-Json -AsHashtable).fields

# --- One value in a model. A key is a flag of an args list ("--spec"), or a name or dotted path in the document.

function Get-FlagIndex($List, [string]$Flag) { [array]::IndexOf(@($List), $Flag) }

# Strata applies user_args over args, so a flag there is the value in force.
function Get-FlagValue($List, [string]$Flag, [string]$Type) {
    $at = Get-FlagIndex $List $Flag
    if ($Type -eq 'switch') { return $at -ge 0 }
    if ($at -ge 0) { @($List)[$at + 1] }
}

function Get-RawSetting([string]$Engine, $Model, $Field) {
    $key = $Field.key
    if ($key.StartsWith('--')) {
        if ($Engine -eq 'ninfer') { return Get-FlagValue ("$($Model.args)" -split '\s+') $key $Field.type }
        $list = if ((Get-FlagIndex $Model.user_args $key) -ge 0) { $Model.user_args } else { $Model.args }
        return Get-FlagValue $list $key $Field.type
    }
    if ($Engine -eq 'ninfer' -and $key -eq 'vision') { return $Model.vision -ne $false }
    $name, $inner = $key -split '\.', 2
    $value = $Model[$name]
    if (-not $inner) { return $value }
    # A router preset holds chat-template-kwargs as JSON text.
    if ($value -is [string]) { $value = $value | ConvertFrom-Json -AsHashtable }
    if ($value) { $value[$inner] }
}

function ConvertTo-FlagText($Value) { [Convert]::ToString($Value, [cultureinfo]::InvariantCulture) }

# The list with the flag set to the value ($false removes a switch), its other entries in place.
function Set-FlagValue($List, [string]$Flag, $Value) {
    $items = [Collections.Generic.List[string]]::new([string[]]@($List | Where-Object { $_ -ne '' }))
    $at = $items.IndexOf($Flag)
    if ($Value -is [bool]) {
        if ($Value -and $at -lt 0) { $items.Add($Flag) }
        elseif (-not $Value -and $at -ge 0) { $items.RemoveAt($at) }
    }
    elseif ($at -ge 0) { $items[$at + 1] = ConvertTo-FlagText $Value }
    else { $items.Add($Flag); $items.Add((ConvertTo-FlagText $Value)) }
    , $items.ToArray()
}

function Set-RawSetting([string]$Engine, $Model, $Field, $Value) {
    $key = $Field.key
    if ($key.StartsWith('--')) {
        if ($Engine -eq 'ninfer') { $Model.args = (Set-FlagValue ("$($Model.args)" -split '\s+') $key $Value) -join ' '; return }
        $Model.args = Set-FlagValue $Model.args $key $Value
        $at = Get-FlagIndex $Model.user_args $key
        if ($at -ge 0) {
            $width = if ($Field.type -eq 'switch') { 1 } else { 2 }
            $rest = [Collections.Generic.List[string]]::new([string[]]$Model.user_args)
            $rest.RemoveRange($at, $width)
            $Model.user_args = $rest.ToArray()
        }
        return
    }
    $name, $inner = $key -split '\.', 2
    if (-not $inner) {
        $Model[$name] = if ($Engine -eq 'router') { ConvertTo-FlagText $Value } else { $Value }
        foreach ($twin in $Field.alsoSet) { if ($Model.Contains($twin)) { $Model[$twin] = $Value } }
        return
    }
    if ($Model[$name] -is [string]) {
        $block = $Model[$name] | ConvertFrom-Json -AsHashtable
        $block[$inner] = $Value
        $Model[$name] = $block | ConvertTo-Json -Compress -Depth 10
        return
    }
    if (-not $Model[$name]) { $Model[$name] = [ordered]@{} }
    $Model[$name][$inner] = $Value
}

# --- What applies to a model, and what a value may be.

# The value in the field's type, or $null when it is not one.
function ConvertTo-SettingValue($Field, $Value) {
    $number = 0.0
    switch ($Field.type) {
        'switch' { if ($Value -is [bool]) { return $Value } }
        'choice' { if ($Value -is [string] -or $Value -is [ValueType]) { return ConvertTo-FlagText $Value } }
        'ratio' { if ("$Value" -match '^\d+(\.\d+)?(,\d+(\.\d+)?)+$') { return "$Value" } }
        default {
            if ($Value -is [bool] -or -not [double]::TryParse((ConvertTo-FlagText $Value), 'Float', [cultureinfo]::InvariantCulture, [ref]$number) -or
                -not [double]::IsFinite($number)) { return }
            if ($Field.type -eq 'float') { return $number }
            if ($number -eq [math]::Truncate($number) -and [math]::Abs($number) -lt 1e15) { return [long]$number }
        }
    }
}

function Test-FieldApplies([string]$Engine, $Model, $Field, $BuiltIn) {
    if ($Field.engine -ne $Engine) { return $false }
    if ($Field.arch -and $Field.arch -ne $(if ($Model.arch -like 'qwen4*') { 'qwen4' } else { 'flash' })) { return $false }
    if ($Field.needs -eq 'set') { return $null -ne $BuiltIn }
    if ($Field.needs) { return [bool]$Model[$Field.needs] }
    $true
}

# Rows of key, value (the built-in one; $null when the launch file leaves it to the engine) and the field's own properties.
function Get-ModelSettings([string]$Engine, $Model) {
    foreach ($field in $LoadSettingFields) {
        $raw = Get-RawSetting $Engine $Model $field
        if (-not (Test-FieldApplies $Engine $Model $field $raw)) { continue }
        $value = if ($null -ne $raw) { ConvertTo-SettingValue $field $raw }
        $options = if ($field.optionsFrom -eq 'effort') { Get-RouterEfforts $Model } else { $field.options }
        # A launch file may use a value the list does not offer; it stays a choice for that model.
        if ($options -and $null -ne $value -and $value -notin $options) { $options = @($value) + $options }
        $row = [ordered]@{ key = $field.key; value = $value; label = $field.label; type = $field.type }
        if ($options) { $row.options = @($options) }
        foreach ($name in 'min', 'max', 'step', 'hint') { if ($null -ne $field[$name]) { $row[$name] = $field[$name] } }
        $row.common = [bool]$field.common
        $row.field = $field
        [pscustomobject]$row
    }
}

function Confirm-LoadSettings([string]$Engine, $Model, $Settings) {
    $rows = @{}
    foreach ($row in Get-ModelSettings $Engine $Model) { $rows[$row.key] = $row }
    $changed = [ordered]@{}
    foreach ($key in $Settings.Keys | Sort-Object) {
        $row = $rows[$key]
        if (-not $row) {
            if ($LoadSettingFields | Where-Object { $_.engine -eq $Engine -and $_.key -ceq $key }) { throw "'$key' does not apply to this model." }
            throw "'$key' is not a setting that can be changed."
        }
        $given = $Settings[$key]
        $value = ConvertTo-SettingValue $row.field $given
        if ($null -eq $value) {
            $wanted = @{ int = 'a whole number'; float = 'a number'; switch = 'on or off'; ratio = 'two or more numbers with commas'; choice = 'one of the listed values' }[$row.type]
            throw "$($row.label) must be $wanted, not $given."
        }
        if ($row.type -eq 'choice' -and $value -cnotin $row.options) { throw "$($row.label) must be one of $($row.options -join ', '), not $value." }
        if ($row.type -in 'int', 'float' -and $value -ne $row.value -and ($value -lt $row.min -or $value -gt $row.max)) {
            throw "$($row.label) must be between $(ConvertTo-FlagText $row.min) and $(ConvertTo-FlagText $row.max), not $(ConvertTo-FlagText $value)."
        }
        if ($null -eq $row.value -or $value -ne $row.value) { $changed[$row.key] = $value }
    }
    $changed
}

function Set-LoadSettings([string]$Engine, $Model, $Settings) {
    $rows = @(Get-ModelSettings $Engine $Model)
    foreach ($key in @($Settings.Keys)) { Set-RawSetting $Engine $Model ($rows | Where-Object key -ceq $key).field $Settings[$key] }
}

# --- The layers.

# A saved value the model no longer takes (its launch file changed since) is left out with a warning: it must not keep
# an engine from starting.
function Get-SavedSettings([string]$Engine, [string]$Id, $Model, [string]$Saved) {
    $good = [ordered]@{}
    if (-not $Saved -or -not (Test-Path -LiteralPath $Saved)) { return $good }
    try { $row = (Get-Content -LiteralPath $Saved -Raw | ConvertFrom-Json -AsHashtable)[$Engine]?[$Id] }
    catch { Write-Warning "$Saved could not be read, so no saved setting applies: $($_.Exception.Message)"; return $good }
    if (-not $row) { return $good }
    foreach ($key in $row.Keys) {
        try {
            $one = Confirm-LoadSettings $Engine $Model @{ $key = $row[$key] }
            foreach ($name in $one.Keys) { $good[$name] = $one[$name] }
        }
        catch { Write-Warning "Saved setting of $Id left out: $($_.Exception.Message)" }
    }
    $good
}

function Get-ActiveSettings([string]$Engine, [string]$Id, $Model, [string]$Saved, [string]$Settings) {
    if (-not $Settings) { return Get-SavedSettings $Engine $Id $Model $Saved }
    $once = Get-Content -LiteralPath $Settings -Raw | ConvertFrom-Json -AsHashtable
    if ($once.engine -ne $Engine -or $once.id -cne $Id) { throw "$Settings holds the settings of $($once.engine)/$($once.id), not $Engine/$Id." }
    Confirm-LoadSettings $Engine $Model $once.settings
}

# The settings an engine was started with, for the tray (also one started later): { once: <id or null>, settings: { <id>: {...} } }.
function Write-RunningRecord([string]$Path, [string]$OnceId, $ById) {
    . (Join-Path $PSScriptRoot 'replace-file.ps1')
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    $record = [ordered]@{ once = $(if ($OnceId) { $OnceId }); settings = $ById }
    $null = Set-FileText $Path ($record | ConvertTo-Json -Depth 5)
}

# The run script to start a Strata size with: its own when nothing changes, else a copy in $OutDir that names a config
# with the changes. Both keep the size's name, which the tray reads from the server's command line.
function New-StrataRun([string]$Size, [string]$StrataDir, [string]$OutDir, $Settings) {
    $script = Join-Path $StrataDir "run-$Size.bat"
    if (-not $Settings.Count) { return $script }
    $source = Join-Path $StrataDir "strata-$Size.json"
    $text = Get-Content -LiteralPath $script -Raw
    if (-not $text -or -not $text.Contains($source, [StringComparison]::OrdinalIgnoreCase)) { throw "$script does not name $source, so its settings cannot be changed." }
    $config = Get-Content -LiteralPath $source -Raw | ConvertFrom-Json -AsHashtable
    Set-LoadSettings 'strata' $config $Settings
    New-Item -ItemType Directory -Force $OutDir | Out-Null
    $target = Join-Path $OutDir "strata-$Size.json"
    $config | ConvertTo-Json -Depth 20 | Set-Content -LiteralPath $target -Encoding utf8NoBOM
    $run = Join-Path $OutDir "run-$Size.bat"
    Set-Content -LiteralPath $run -Value $text.Replace($source, $target, [StringComparison]::OrdinalIgnoreCase) -NoNewline
    $run
}
