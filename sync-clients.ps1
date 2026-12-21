# Passes a model's saved context on to the clients that keep their own copy (README § Changing a model's settings). The tray
# runs it after a save or a restore: opencode's providers are regenerated (its front-door entries carry every engine's
# context), VS Code's entry is changed for a router preset or ninfer profile, and Pi's for a ninfer profile. Pi asks
# the router and Strata itself, and start-strata.ps1 updates Strata's entries when a size starts.
#   .\sync-clients.ps1 -Engine router -Id <preset>      (ninfer: -Id <profile>; strata: -Id <size>)
param(
    [Parameter(Mandatory)][ValidateSet('router', 'strata', 'ninfer')][string]$Engine,
    [Parameter(Mandatory)][string]$Id,
    [string]$Presets = (Join-Path $PSScriptRoot 'presets.ini'),
    [string]$NinferProfiles = (Join-Path $PSScriptRoot 'ninfer-profiles.json'),
    [string]$StrataDir = (& { . (Join-Path $PSScriptRoot 'strata-dir.ps1'); $StrataDir }),
    [string]$Saved = (Join-Path $PSScriptRoot 'load-settings.saved.json'),
    [string]$OpencodeConfig = (Join-Path $HOME '.config\opencode\opencode.jsonc'),
    [string]$VsCodeModels = (Join-Path $env:APPDATA 'Code\User\chatLanguageModels.json'),
    [string]$PiModels = (Join-Path $HOME '.pi\agent\models.json')
)
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'model-sources.ps1')
. (Join-Path $PSScriptRoot 'client-context.ps1')

if ($Engine -eq 'router') {
    $model = (Get-RouterModels $Presets)[$Id]
    if ($model) {
        Set-LoadSettings 'router' $model (Get-SavedSettings 'router' $Id $model $Saved)
        $null = Set-VsCodeContext $VsCodeModels $Id 8410 (Get-RouterContext $model)
    }
}
elseif ($Engine -eq 'ninfer') {
    $row = Get-NinferProfiles $NinferProfiles $Saved | Where-Object Profile -ceq $Id
    if ($row) {
        $null = Set-VsCodeContext $VsCodeModels $row.Id 8412 $row.Context
        $null = Set-PiContext $PiModels $row.Id $row.Context
    }
}
if (Test-Path -LiteralPath $OpencodeConfig) {
    & (Join-Path $PSScriptRoot 'sync-opencode.ps1') -Config $OpencodeConfig -StrataDir $StrataDir -Presets $Presets -NinferProfiles $NinferProfiles -Saved $Saved
}
