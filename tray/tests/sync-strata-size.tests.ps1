# Tests for sync-strata-size.ps1: each run names a started Strata size and the checks read back the record and a
# temp copy of a VS Code chatLanguageModels.json. Strata sizes are the fixtures plus a 3-slot size sharing big-model.
# Run by test-model-finder.ps1; exits 1 when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$Script = Join-Path $Root 'sync-strata-size.ps1'
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    if ("$Actual" -ceq "$Expected") { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected '$Expected'`n        actual   '$Actual'"; $script:Failures++ }
}

$out = Join-Path ([IO.Path]::GetTempPath()) "sync-strata-size-test-$PID"
New-Item -ItemType Directory -Force $out | Out-Null
try {
    $strataDir = Join-Path $out 'strata'
    Copy-Item (Join-Path $PSScriptRoot 'fixtures\strata') $strataDir -Recurse
    Set-Content (Join-Path $strataDir 'strata-big-par3.json') '{ "model_name": "big-model", "gpu": [0, 1], "args": ["--max-context", "65536", "--vision", "--batch", "3"] }'
    Set-Content (Join-Path $strataDir 'run-big-par3.bat') ''

    # VS Code's layout: tabs, CRLF, one group per engine. The router entry has the Strata entry's id and numbers, and
    # blind-model is a Strata id only one size has.
    $entry = "`t`t`t{{`r`n`t`t`t`t`"id`": `"{0}`",`r`n`t`t`t`t`"url`": `"http://127.0.0.1:{1}/v1/chat/completions`",`r`n`t`t`t`t`"maxInputTokens`": {2},`r`n`t`t`t`t`"maxOutputTokens`": 32768`r`n`t`t`t}}"
    $text = "[`r`n`t{`r`n`t`t`"name`": `"Router`",`r`n`t`t`"models`": [`r`n" + ($entry -f 'big-model', 8410, 229376) +
        "`r`n`t`t]`r`n`t},`r`n`t{`r`n`t`t`"name`": `"Strata`",`r`n`t`t`"models`": [`r`n" +
        ($entry -f 'blind-model', 8411, 65536) + ",`r`n" + ($entry -f 'big-model', 8411, 229376) + "`r`n`t`t]`r`n`t}`r`n]`r`n"
    $models = Join-Path $out 'chatLanguageModels.json'
    $record = Join-Path $out 'logs\strata-size'
    function Start-Size([string]$Size, [string]$File = $models) {
        & $Script -Size $Size -Record $record -StrataDir $strataDir -VsCodeModels $File -OpencodeConfig (Join-Path $out 'none.jsonc') | Out-Null
    }
    function Read-Models { [IO.File]::ReadAllText($models) }
    # The Strata big-model entry is the last one; everything before its number must stay as written.
    $before = $text.Substring(0, $text.LastIndexOf('229376'))
    $after = $text.Substring($text.LastIndexOf('229376') + 6)

    [IO.File]::WriteAllText($models, $text)
    Start-Size 'big-par3'
    Check 'the record names the started size' (Get-Content $record -Raw).Trim() 'big-par3'
    # 65,536 per slot less the entry's 32,768 of output.
    Check 'the shared id takes the started size''s input limit; nothing else changes' (Read-Models) ($before + '32768' + $after)

    Start-Size 'big'
    Check 'a larger size puts its limit back (262,144 less 32,768)' (Read-Models) $text

    Start-Size 'blind'
    Check 'a size whose id no other size shares changes nothing' (Read-Models) $text
    Check 'and is recorded' (Get-Content $record -Raw).Trim() 'blind'

    # A byte order mark is kept as found.
    [IO.File]::WriteAllText($models, $text, [Text.UTF8Encoding]::new($true))
    Start-Size 'big-gpu1'
    $bytes = [IO.File]::ReadAllBytes($models)
    Check 'a byte order mark survives the rewrite' "$($bytes[0..2])" '239 187 191'
    Check 'and the number changed (131,072 less 32,768)' (Read-Models) ($before + '98304' + $after)

    Start-Size 'big-par3' (Join-Path $out 'absent.json')
    Check 'a missing VS Code file is not an error' (Test-Path (Join-Path $out 'absent.json')) $false
}
finally { Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$($script:Failures) check(s) failed"; exit 1 }
Write-Host 'All sync-strata-size checks passed.'
