# Runs the model finder's tests: the page's filter and sort rules (node), the catalog builder on fixtures and on the
# real launch files (tray\tests\model-catalog.tests.ps1), remove-model.ps1 on fixtures in a temp folder
# (tray\tests\remove-model.tests.ps1), the settings a load may change (tray\tests\load-settings.tests.ps1), sync-opencode.ps1 on fixtures and the real launch files into a temp config
# (tray\tests\sync-opencode.tests.ps1), sync-strata-size.ps1 on a temp VS Code file
# (tray\tests\sync-strata-size.tests.ps1), the Pi extension against a fake Strata /health
# (tray\tests\pi-strata-context.tests.ps1), usage-report.ps1 on a fixture log (tray\tests\usage-report.tests.ps1),
# what memory-saver.ps1 offers to close (tray\tests\memory-saver.tests.ps1), bench-alternate.py against a fake server
# (tray\tests\bench_alternate_tests.py), ask-video.py against a fake server (tray\tests\ask_video_tests.py, needs
# ffmpeg), and the tray's listener (tray\ModelFinder.cs, built with
# tray\tests\ModelFinderTests.cs on a free loopback port). No engine, no GPU; it writes only in the temp folder. Exit 1
# means a failure.
$ErrorActionPreference = 'Stop'

$Root = $PSScriptRoot
$FrameworkDir = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'
$Out = Join-Path ([IO.Path]::GetTempPath()) 'model-finder-tests'
New-Item -ItemType Directory -Force $Out | Out-Null
$Exe = Join-Path $Out 'ModelFinderTests.exe'
$failed = @()

Write-Host '== page rules (node --test web/model-finder.test.mjs)'
& node --test (Join-Path $Root 'web\model-finder.test.mjs')
if ($LASTEXITCODE -ne 0) { $failed += 'page rules' }

Write-Host '== catalog builder'
& pwsh -NoProfile -File (Join-Path $Root 'tray\tests\model-catalog.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'catalog builder' }

Write-Host '== load settings'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/load-settings.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'load settings' }

Write-Host '== model removal'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/remove-model.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'model removal' }

Write-Host '== opencode sync'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/sync-opencode.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'opencode sync' }

Write-Host '== started Strata size'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/sync-strata-size.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'started Strata size' }

Write-Host '== Pi extension'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/pi-strata-context.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'Pi extension' }

Write-Host '== usage report'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/usage-report.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'usage report' }

Write-Host '== memory saver'
& pwsh -NoProfile -File (Join-Path $Root 'tray/tests/memory-saver.tests.ps1')
if ($LASTEXITCODE -ne 0) { $failed += 'memory saver' }

Write-Host '== alternating bench'
& python (Join-Path $Root 'tray/tests/bench_alternate_tests.py')
if ($LASTEXITCODE -ne 0) { $failed += 'alternating bench' }

Write-Host '== asking about a video'
& python (Join-Path $Root 'tray/tests/ask_video_tests.py')
if ($LASTEXITCODE -ne 0) { $failed += 'asking about a video' }

Write-Host '== listener'
$References = 'System.dll', 'System.Core.dll', 'System.Net.Http.dll', 'System.Web.Extensions.dll', 'System.Windows.Forms.dll' |
    ForEach-Object { "/reference:$(Join-Path $FrameworkDir $_)" }
$output = & (Join-Path $FrameworkDir 'csc.exe') /nologo /target:exe /debug+ "/out:$Exe" @References `
    (Join-Path $Root 'tray\ModelFinder.cs') (Join-Path $Root 'tray\RequestLoop.cs') `
    (Join-Path $Root 'tray\tests\ModelFinderTests.cs')
if ($LASTEXITCODE -ne 0) { $output; $failed += 'listener (build)' }
else {
    & $Exe
    if ($LASTEXITCODE -ne 0) { $failed += 'listener' }
}

if ($failed) { Write-Host "FAILED: $($failed -join ', ')"; exit 1 }
Write-Host 'All model finder tests passed.'
