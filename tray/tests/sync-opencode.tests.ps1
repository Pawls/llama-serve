# Tests for sync-opencode.ps1: each run writes a temp opencode config and the checks read it back. First on the
# fixtures (an output limit reaches the Strata entry and each of its front-door sizes, and no other model), then on the
# real launch files (Qwen4's limit is the model card's). Run by test-model-finder.ps1; exits 1 when a check fails.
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
function Sync([string]$Name, [hashtable]$Arguments) {
    $config = Join-Path $out "$Name.jsonc"
    & $Script -Config $config @Arguments | Out-Null
    (Get-Content $config -Raw | ConvertFrom-Json -AsHashtable).providers
}

try {
    Write-Host 'fixtures'
    $p = Sync 'fixtures' @{
        StrataDir = Join-Path $Fixtures 'strata'; Presets = Join-Path $Fixtures 'presets.ini'
        NinferProfiles = Join-Path $Fixtures 'ninfer-profiles.json'; OutputLimits = @{ 'big-model' = 393216 }
    }
    Check 'Strata entry carries the output limit' $p.strata.models['big-model'].limit.output 393216
    Check 'front door, first size' $p.'llama-serve'.models['strata/big'].limit.output 393216
    Check 'front door, second size' $p.'llama-serve'.models['strata/big-gpu1'].limit.output 393216
    Check 'a model without a limit gets none' $p.strata.models['blind-model'].limit.Contains('output') $false

    # Qwen's model card (Qwen/Qwen4-35B-A3B, Best Practices § Adequate Output Length): 262,144 reasoning + 131,072 answer.
    Write-Host 'real launch files'
    $p = Sync 'real' @{}
    Check 'Qwen4 on Strata' $p.strata.models['qwen4-35b-a3b-ud-q4_k_xl'].limit.output 393216
    Check 'Qwen4 Q8 on the front door' $p.'llama-serve'.models['strata/qwen4-35b-a3b-custom-ud-q8-k-xl'].limit.output 393216
}
finally { Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$($script:Failures) check(s) failed"; exit 1 }
Write-Host 'All sync-opencode checks passed.'
