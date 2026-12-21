# Removes one model completely, as the model finder's Delete button asks (README.md § Using the model finder): the
# files no other entry uses, through every hardlink and hub snapshot link, then its launch definition (a presets.ini
# section with the comment block above it; a Strata size's config, run script, log and .bak; a ninfer profile), its
# model-catalog.json row, its saved settings, its Pi and VS Code entries when nothing left on its engine serves the model id, and opencode's
# providers (sync-opencode.ps1). The tray's front door runs it (POST /switchboard/remove) and refuses first while
# the model is loaded; this script does not check that.
#   .\remove-model.ps1 -Engine router -Id <preset> -WhatIf    print the plan, change nothing
#   .\remove-model.ps1 -Engine strata -Id <size>              remove it (ninfer: -Id <profile>)
#   .\remove-model.ps1 -UnusedPath <path> [-WhatIf]           delete a folder or file the catalog lists as unused
#   .\remove-model.ps1 -CachePath <ninfer cache .pfx> [-WhatIf]   clear a ninfer context cache
# -UnusedPath deletes only a path a fresh catalog scan lists under "unused" (every link of each file, a file's .done
# marker, then the emptied folders); -CachePath only a .pfx directly in the ninfer folder's cache. The front door
# refuses a cache clear while ninfer runs, which writes its cache on shutdown.
# Prints one JSON object: engine, id, modelId, dryRun, delete [{path, bytes, links}], keep [{path, usedBy}], edits,
# bytesFreed, notes, deleted. On failure it exits 1 and adds error {message, type}. Files are deleted one by one and
# the first failure stops it before any config edit; nothing is rolled back. Every path is a parameter (the tests'
# fixtures). The router keeps a removed preset until its next start.
param(
    [string]$Engine,
    [string]$Id,
    [string]$UnusedPath,
    [string]$CachePath,
    [switch]$WhatIf,
    [string]$Presets = (Join-Path $PSScriptRoot 'presets.ini'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    [string]$NinferScript = (Join-Path $PSScriptRoot 'start-ninfer.ps1'),
    [string]$StrataScript = (Join-Path $PSScriptRoot 'start-strata.ps1'),
    [string]$NinferProfiles = (Join-Path $PSScriptRoot 'ninfer-profiles.json'),
    [string]$Metadata = (Join-Path $PSScriptRoot 'model-catalog.json'),
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    [string]$PiModels = (Join-Path $HOME '.pi\agent\models.json'),
    [string]$VsCodeModels = (Join-Path $env:APPDATA 'Code\User\chatLanguageModels.json'),
    [string]$OpencodeConfig = (Join-Path $HOME '.config\opencode\opencode.jsonc'),
    # The catalog's scan roots; unset keeps model-catalog.ps1's defaults.
    [string]$ModelsDir,
    [string]$StrataDataDir
)
$ErrorActionPreference = 'Stop'
$WarningPreference = 'SilentlyContinue'   # a warning would reach stdout, which must hold one JSON object
. (Join-Path $PSScriptRoot 'model-sources.ps1')
. (Join-Path $PSScriptRoot 'model-files.ps1')
# The tray reads stdout as UTF-8; a path may not be ASCII.
[Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)

$result = [ordered]@{ engine = $Engine; id = $Id; modelId = $null; dryRun = $WhatIf.IsPresent; delete = @(); keep = @()
    edits = @(); bytesFreed = 0; notes = @(); deleted = [Collections.Generic.List[string]]::new() }

function Write-Result([int]$Code) {
    $result.deleted = @($result.deleted)
    [Console]::Out.WriteLine(($result | ConvertTo-Json -Depth 6 -Compress))
    exit $Code
}
function Stop-Removal([string]$Type, [string]$Message) {
    $result.error = [ordered]@{ message = $Message; type = $Type }
    Write-Result 1
}

# --- JSONC: the Pi and ninfer files carry // comments that a JSON round trip would drop, so an entry is removed as
# text: its own lines, the comma that joined it, and a // block directly above it unless that block heads the next
# sibling too (AGENTS.md: Pi's comments head groups of pins).

class JsoncNode {
    [string]$Kind      # object, array, string or scalar
    [int]$Start
    [int]$End          # one past its last character
    [string]$String    # a string's value
    [Collections.Generic.List[object]]$Items = [Collections.Generic.List[object]]::new()
}

class JsoncItem {
    [string]$Key       # an object member's key; $null for an array element
    [int]$Start        # the key's opening quote, or the element's first character
    [JsoncNode]$Value
    [int]$Comma = -1   # the comma after it
}

class JsoncReader {
    hidden [string]$Text
    hidden [int]$At

    static [JsoncNode] Parse([string]$Text) {
        $reader = [JsoncReader]::new()
        $reader.Text = $Text
        $reader.Skip()
        $root = $reader.Value()
        $reader.Skip()
        if ($reader.At -lt $Text.Length) { throw "Unexpected text at offset $($reader.At)." }
        return $root
    }

    hidden [void] Skip() {
        while ($this.At -lt $this.Text.Length) {
            $c = $this.Text[$this.At]
            $next = if ($this.At + 1 -lt $this.Text.Length) { $this.Text[$this.At + 1] } else { [char]0 }
            if ([char]::IsWhiteSpace($c)) { $this.At++ }
            elseif ($c -eq '/' -and $next -eq '/') {
                $nl = $this.Text.IndexOf("`n", $this.At)
                $this.At = if ($nl -lt 0) { $this.Text.Length } else { $nl }
            }
            elseif ($c -eq '/' -and $next -eq '*') {
                $close = $this.Text.IndexOf('*/', $this.At + 2)
                if ($close -lt 0) { throw 'Unclosed /* comment.' }
                $this.At = $close + 2
            }
            else { return }
        }
    }

    hidden [char] Peek() {
        if ($this.At -ge $this.Text.Length) { throw 'Unexpected end of JSON.' }
        return $this.Text[$this.At]
    }

    hidden [JsoncNode] Value() {
        $node = [JsoncNode]::new()
        $node.Start = $this.At
        $c = $this.Peek()
        if ($c -eq '{' -or $c -eq '[') {
            $node.Kind = if ($c -eq '{') { 'object' } else { 'array' }
            $close = if ($c -eq '{') { [char]'}' } else { [char]']' }
            $this.At++
            $this.Skip()
            while ($this.Peek() -ne $close) {
                $item = [JsoncItem]::new()
                $item.Start = $this.At
                if ($node.Kind -eq 'object') {
                    $key = $this.Value()
                    if ($key.Kind -ne 'string') { throw "Expected a key at offset $($key.Start)." }
                    $item.Key = $key.String
                    $this.Skip()
                    if ($this.Peek() -ne ':') { throw "Expected : at offset $($this.At)." }
                    $this.At++
                    $this.Skip()
                }
                $item.Value = $this.Value()
                $node.Items.Add($item)
                $this.Skip()
                if ($this.Peek() -eq ',') { $item.Comma = $this.At; $this.At++; $this.Skip() }
                elseif ($this.Peek() -ne $close) { throw "Expected , or $close at offset $($this.At)." }
            }
            $this.At++
        }
        elseif ($c -eq '"') {
            $i = $this.At + 1
            while ($i -lt $this.Text.Length -and $this.Text[$i] -ne '"') { $i += if ($this.Text[$i] -eq '\') { 2 } else { 1 } }
            if ($i -ge $this.Text.Length) { throw "Unclosed string at offset $($this.At)." }
            $node.Kind = 'string'
            $node.String = [regex]::Unescape($this.Text.Substring($this.At + 1, $i - $this.At - 1))
            $this.At = $i + 1
        }
        else {
            while ($this.At -lt $this.Text.Length -and ',}]/'.IndexOf($this.Text[$this.At]) -lt 0 -and
                   -not [char]::IsWhiteSpace($this.Text[$this.At])) { $this.At++ }
            if ($this.At -eq $node.Start) { throw "Unexpected '$c' at offset $($this.At)." }
            $node.Kind = 'scalar'
        }
        $node.End = $this.At
        return $node
    }
}

# Path steps: a string is an object member's key; a one-entry hashtable is the array element whose object has that
# string member (@{ id = 'x' }). A path that is not there leaves the text as it is.
function Remove-JsoncEntry([string]$Text, [object[]]$Path) {
    $node = [JsoncReader]::Parse($Text)
    for ($step = 0; $step -lt $Path.Count; $step++) {
        $at = Find-JsoncItem $node $Path[$step]
        if ($at -lt 0) { return $Text }
        if ($step -eq $Path.Count - 1) { return Remove-JsoncItemAt $Text $node $at }
        $node = $node.Items[$at].Value
    }
}

function Find-JsoncItem([JsoncNode]$Node, $Step) {
    for ($i = 0; $i -lt $Node.Items.Count; $i++) {
        $item = $Node.Items[$i]
        if ($Step -is [string]) {
            if ($Node.Kind -eq 'object' -and $item.Key -ceq $Step) { return $i }
            continue
        }
        $name = @($Step.Keys)[0]
        $member = $item.Value.Items | Where-Object Key -ceq $name | Select-Object -First 1
        if ($Node.Kind -eq 'array' -and $member -and $member.Value.String -ceq $Step[$name]) { return $i }
    }
    -1
}

function Get-LineStart([string]$Text, [int]$At) {
    if ($At -le 0) { return 0 }
    $Text.LastIndexOf("`n", $At - 1) + 1
}

function Remove-JsoncItemAt([string]$Text, [JsoncNode]$Node, [int]$Index) {
    $items = $Node.Items
    $item = $items[$Index]
    $start = $item.Start
    $end = if ($item.Comma -ge 0) { $item.Comma + 1 } else { $item.Value.End }
    # The last item leaves the comma before it dangling.
    $prevComma = if ($item.Comma -lt 0 -and $Index -gt 0) { $items[$Index - 1].Comma } else { -1 }
    $lineStart = Get-LineStart $Text $start
    $nl = $Text.IndexOf("`n", $end)
    $lineEnd = if ($nl -lt 0) { $Text.Length } else { $nl + 1 }
    if ($Text.Substring($lineStart, $start - $lineStart).Trim() -eq '' -and
        $Text.Substring($end, $lineEnd - $end).Trim() -match '^(//.*)?$') {
        $start = $lineStart
        $end = $lineEnd
        $top = $start
        while ($top -gt 0) {
            $above = Get-LineStart $Text ($top - 1)
            if (-not $Text.Substring($above, $top - $above).Trim().StartsWith('//')) { break }
            $top = $above
        }
        $next = if ($Index + 1 -lt $items.Count) { $items[$Index + 1] }
        $gap = if ($next) { $Text.Substring($end, $next.Start - $end) }
        $headsNext = $next -and $gap -notmatch "`n" -and $gap.Trim() -eq ''
        if (-not $headsNext) { $start = $top }
    }
    $Text = $Text.Remove($start, $end - $start)
    if ($prevComma -ge 0) { $Text = $Text.Remove($prevComma, 1) }
    $Text
}

# A section runs from the ; block directly above its [id] line to the line before the next section's ; block. The
# last section also takes the blank lines above it, so the file does not end in them.
function Remove-IniSection([string]$Text, [string]$Section) {
    $final = $Text.EndsWith("`n")
    $body = if ($final) { $Text.Substring(0, $Text.Length - 1) } else { $Text }
    $lines = [Collections.Generic.List[string]]::new([string[]]($body -split "`n"))
    $header = -1
    for ($i = 0; $i -lt $lines.Count; $i++) { if ($lines[$i].Trim() -ceq "[$Section]") { $header = $i; break } }
    if ($header -lt 0) { return $Text }
    $leadOf = { param($At) while ($At -gt 0 -and $lines[$At - 1].TrimStart().StartsWith(';')) { $At-- }; $At }
    $first = & $leadOf $header
    $nextHeader = -1
    for ($i = $header + 1; $i -lt $lines.Count; $i++) { if ($lines[$i] -match '^\s*\[.+\]\s*$') { $nextHeader = $i; break } }
    if ($nextHeader -ge 0) { $last = (& $leadOf $nextHeader) - 1 }
    else {
        $last = $lines.Count - 1
        while ($first -gt 0 -and $lines[$first - 1].Trim() -eq '') { $first-- }
    }
    $lines.RemoveRange($first, $last - $first + 1)
    ($lines -join "`n") + $(if ($final) { "`n" } else { '' })
}

function Read-Text([string]$Path) { [IO.File]::ReadAllText($Path) }

function Write-Text([string]$Path, [string]$Text) {
    $head = [byte[]]::new(3)
    $stream = [IO.File]::OpenRead($Path)
    try { $count = $stream.Read($head, 0, 3) } finally { $stream.Dispose() }
    $bom = $count -eq 3 -and $head[0] -eq 0xEF -and $head[1] -eq 0xBB -and $head[2] -eq 0xBF
    [IO.File]::WriteAllText($Path, $Text, [Text.UTF8Encoding]::new($bom))
}

# Never a folder less than four levels below the drive root: F:\AI\models\llm and its peers stay even when empty.
function Remove-EmptyFolders([string[]]$Paths) {
    foreach ($folder in $Paths | ForEach-Object { Split-Path $_ } | Sort-Object -Unique) {
        while ($folder.TrimEnd('\').Split('\').Count -ge 5 -and (Test-Path -LiteralPath $folder) -and
               -not (Get-ChildItem -LiteralPath $folder -Force | Select-Object -First 1)) {
            Remove-Item -LiteralPath $folder -Force
            $folder = Split-Path $folder
        }
    }
}

# The catalog's own view of every entry's files, so preview and removal agree with the page.
function Get-Catalog {
    $catalogFile = Join-Path ([IO.Path]::GetTempPath()) "remove-model-$PID.json"
    $roots = @{}
    if ($ModelsDir) { $roots.ModelsDir = $ModelsDir }
    if ($StrataDataDir) { $roots.StrataDataDir = $StrataDataDir }
    try {
        $null = & (Join-Path $PSScriptRoot 'model-catalog.ps1') -Out $catalogFile -Presets $Presets -StrataDir $StrataDir `
            -NinferScript $NinferScript -NinferProfiles $NinferProfiles -Metadata $Metadata -Saved $Saved @roots 3>$null 6>$null
        Get-Content -LiteralPath $catalogFile -Raw | ConvertFrom-Json
    }
    catch { Stop-Removal 'catalog_failed' "Could not build the catalog: $($_.Exception.Message)" }
    finally { Remove-Item -LiteralPath $catalogFile -Force -ErrorAction SilentlyContinue }
}

# Deletes every link of each planned file; the first failure stops the script with what went before it reported.
function Remove-Planned($Delete) {
    foreach ($file in $Delete) {
        foreach ($link in $file.links) {
            try { Remove-Item -LiteralPath $link -Force }
            catch { Stop-Removal 'delete_failed' "Could not delete ${link}: $($_.Exception.Message)" }
            $result.deleted.Add($link)
        }
    }
}

# Upstream's own files in the Strata clone (data\expert-profile.bin, read by three Flash-Next sizes) are never deleted:
# AGENTS.md keeps the clone untouched. Its untracked files, such as a size's learned profile, go with the size.
function Get-CloneTracked([string[]]$Paths) {
    $clone = Split-Path $StrataDir
    $inClone = @($Paths | Where-Object { $_.StartsWith($clone + '\', [StringComparison]::OrdinalIgnoreCase) })
    if (-not $inClone -or -not (Test-Path -LiteralPath (Join-Path $clone '.git'))) { return }
    $relative = $inClone | ForEach-Object { [IO.Path]::GetRelativePath($clone, $_) }
    $tracked = @(git -C $clone ls-files --full-name -- @relative 2>$null)
    if ($LASTEXITCODE -ne 0) { return $inClone }   # cannot tell, so keep them all
    $trackedFull = $tracked | ForEach-Object { [IO.Path]::GetFullPath((Join-Path $clone $_)) }
    $inClone | Where-Object { $_ -in $trackedFull }
}

# The default of a script's -<Name> parameter, or null.
function Get-ParamDefault([string]$Script, [string]$Name) {
    if (-not (Test-Path -LiteralPath $Script)) { return }
    $ast = [Management.Automation.Language.Parser]::ParseFile($Script, [ref]$null, [ref]$null)
    $param = $ast.ParamBlock.Parameters | Where-Object { $_.Name.VariablePath.UserPath -eq $Name }
    $param.DefaultValue.Value
}

function New-Planned($Fact) {
    [ordered]@{ path = $Fact.Path; bytes = [long]$Fact.Bytes; links = @($Fact.Links) + @(Get-SnapshotLinks $Fact.Links) }
}

if ($CachePath) {
    $cacheDir = [IO.Path]::GetFullPath((Join-Path (Get-NinferDir $NinferScript) 'cache'))
    $full = [IO.Path]::GetFullPath($CachePath)
    $item = Get-Item -LiteralPath $full -Force -ErrorAction SilentlyContinue
    if (-not $item -or $item.PSIsContainer -or $item.Extension -ne '.pfx' -or
        -not [string]::Equals((Split-Path $full), $cacheDir, [StringComparison]::OrdinalIgnoreCase)) {
        Stop-Removal 'bad_cache_path' "$full is not a context cache (.pfx) in $cacheDir."
    }
    $result.path = $full
    $result.delete = @([ordered]@{ path = $full; bytes = $item.Length; links = @($full) })
    $result.bytesFreed = $item.Length
    $result.notes = @('Loses nothing permanent: the next long conversation reads its prompt again.')
    if ($WhatIf) { Write-Result 0 }
    Remove-Planned $result.delete
    Write-Result 0
}

if ($UnusedPath) {
    $full = [IO.Path]::GetFullPath($UnusedPath).TrimEnd('\')
    $row = (Get-Catalog).unused | Where-Object { [string]::Equals($_.path, $full, [StringComparison]::OrdinalIgnoreCase) } |
        Select-Object -First 1
    if (-not $row) { Stop-Removal 'not_unused' "$full is not listed as unused: a model uses it, it is outside the scanned folders, or it is gone." }
    $result.path = $row.path
    $delete = [Collections.Generic.List[object]]::new()
    foreach ($group in @(Get-FileFacts $row.path) | Group-Object Id) { $delete.Add((New-Planned $group.Group[0])) }
    $marker = "$($row.path).done"
    if (-not $row.folder -and (Test-Path -LiteralPath $marker)) {
        $delete.Add([ordered]@{ path = $marker; bytes = (Get-Item -LiteralPath $marker).Length; links = @($marker) })
    }
    $result.delete = @($delete)
    $result.bytesFreed = [long](($delete | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum)
    $result.notes = @($row.note)
    if ($WhatIf) { Write-Result 0 }
    Remove-Planned $delete
    # What is left in a folder is symlinks and empty folders.
    if ($row.folder -and (Test-Path -LiteralPath $row.path)) {
        try { Remove-Item -LiteralPath $row.path -Recurse -Force }
        catch { Stop-Removal 'delete_failed' "Files deleted, but $($row.path) stays: $($_.Exception.Message)" }
    }
    try { Remove-EmptyFolders (@($result.deleted) + @($row.path)) }
    catch { $result.notes = @($row.note, "An emptied folder stays: $($_.Exception.Message)") }
    Write-Result 0
}

if ($Engine -notin 'router', 'strata', 'ninfer') { Stop-Removal 'bad_request' "Engine must be router, strata or ninfer, not '$Engine'." }
if (-not $Id) { Stop-Removal 'bad_request' 'No -Id given.' }

# --- The plan.
$catalog = Get-Catalog

$siblings = @($catalog.entries | Where-Object engine -eq $Engine)
$entry = $siblings | Where-Object id -ceq $Id | Select-Object -First 1
if (-not $entry) { Stop-Removal 'not_found' "No $Engine model named '$Id'." }
$others = @($siblings | Where-Object id -cne $Id)
$result.modelId = $entry.modelId
if ($Engine -eq 'ninfer' -and -not $others) {
    Stop-Removal 'last_profile' "'$Id' is the last ninfer profile; start-ninfer.ps1 needs one."
}

$delete = [Collections.Generic.List[object]]::new()
$keep = [Collections.Generic.List[object]]::new()
$notes = [Collections.Generic.List[string]]::new()
$cloneTracked = @(Get-CloneTracked @($entry.files | Where-Object { -not $_.missing } | ForEach-Object { @($_.links) + $_.path }))
foreach ($file in $entry.files) {
    if ($file.missing) { $notes.Add("Already gone: $($file.path)"); continue }
    if (@($file.sharedWith).Count) { $keep.Add([ordered]@{ path = $file.path; usedBy = @($file.sharedWith) }); continue }
    if (@(@($file.links) + $file.path | Where-Object { $_ -in $cloneTracked }).Count) {
        $keep.Add([ordered]@{ path = $file.path; usedBy = @('the Strata clone (git tracks it)') })
        continue
    }
    $delete.Add((New-Planned ([pscustomobject]@{ Path = $file.path; Bytes = $file.bytes; Links = @($file.links) })))
}
if ($Engine -eq 'strata') {
    foreach ($name in "strata-$Id.json", "run-$Id.bat", "strata-$Id.log", "strata-$Id.json.bak") {
        $path = Join-Path $StrataDir $name
        if (Test-Path -LiteralPath $path) {
            $delete.Add([ordered]@{ path = $path; bytes = (Get-Item -LiteralPath $path).Length; links = @($path) })
        }
    }
}
if ($Engine -eq 'router') { $notes.Add("The router keeps serving '$Id' until its next start.") }
if ($Engine -eq 'strata' -and (Get-ParamDefault $StrataScript 'Model') -ceq $Id) {
    $notes.Add("start-strata.ps1 defaults to '$Id'; a start without -Model fails until its default names another size.")
}
if ($Engine -eq 'ninfer' -and $siblings[0].id -ceq $Id) { $notes.Add("'$($others[0].id)' becomes start-ninfer.ps1's default.") }

# --- Config edits, computed now so a preview lists them and a bad edit stops the removal before any file goes.
$changes = [ordered]@{}
function Add-Change([string]$Path, [scriptblock]$Edit) {
    if (-not (Test-Path -LiteralPath $Path)) { return }
    $old = if ($changes.Contains($Path)) { $changes[$Path] } else { Read-Text $Path }
    $new = & $Edit $old
    if ($new -cne $old) { $changes[$Path] = $new }
}
$clientGroup = @{ router = 'llama.cpp Router'; strata = 'Strata'; ninfer = 'ninfer' }[$Engine]
$modelId = $entry.modelId
$servedElsewhere = @($others | Where-Object modelId -ceq $modelId | ForEach-Object id)
try {
    switch ($Engine) {
        'router' { Add-Change $Presets { param($t) Remove-IniSection $t $Id } }
        'ninfer' { Add-Change $NinferProfiles { param($t) Remove-JsoncEntry $t @('profiles', $Id) } }
    }
    Add-Change $Metadata { param($t) Remove-JsoncEntry $t @('entries', $Id) }
    Add-Change $Saved { param($t) Remove-JsoncEntry $t @($Engine, $Id) }
    if ($servedElsewhere) { $notes.Add("Pi and VS Code keep '$modelId': $($servedElsewhere -join ', ') still serves it.") }
    else {
        $piPath = if ($Engine -eq 'router') { @('providers', 'llama.cpp', 'modelOverrides', $modelId) }
                  else { @('providers', $Engine, 'models', @{ id = $modelId }) }
        Add-Change $PiModels { param($t) Remove-JsoncEntry $t $piPath }
        Add-Change $VsCodeModels { param($t) Remove-JsoncEntry $t @(@{ name = $clientGroup }, 'models', @{ id = $modelId }) }
    }
    # ConvertFrom-Json takes a trailing comma; this parser does not, so it proves each edit left valid JSON.
    $strict = [Text.Json.JsonDocumentOptions]@{ CommentHandling = 'Skip'; AllowTrailingCommas = $false }
    foreach ($path in $changes.Keys | Where-Object { $_ -ne $Presets }) { [Text.Json.JsonDocument]::Parse($changes[$path], $strict).Dispose() }
}
catch { Stop-Removal 'edit_failed' "Could not plan the config edits: $($_.Exception.Message)" }

$result.delete = @($delete)
$result.keep = @($keep)
$result.edits = @($changes.Keys) + @($OpencodeConfig)
$result.bytesFreed = [long](($delete | ForEach-Object { $_.bytes } | Measure-Object -Sum).Sum)
$result.notes = @($notes)
if ($WhatIf) { Write-Result 0 }

# --- The removal.
Remove-Planned $delete
try { Remove-EmptyFolders $result.deleted }
catch { $notes.Add("An emptied folder stays: $($_.Exception.Message)"); $result.notes = @($notes) }
try {
    foreach ($path in $changes.Keys) { Write-Text $path $changes[$path] }
    $null = & (Join-Path $PSScriptRoot 'sync-opencode.ps1') -Config $OpencodeConfig -StrataDir $StrataDir -Presets $Presets `
        -NinferProfiles $NinferProfiles -Saved $Saved 3>$null 6>$null
}
catch { Stop-Removal 'edit_failed' "Files deleted, but a config edit failed: $($_.Exception.Message)" }
Write-Result 0
