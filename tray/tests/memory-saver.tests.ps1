# Tests for which programs memory-saver.ps1 offers to close and which it starts again. It loads the script's functions
# from a temp copy cut off above the mode switch, and the process tables are fixtures with ids no process has, so
# nothing is closed or started. Run by test-model-finder.ps1; exits 1 when a check fails.
$ErrorActionPreference = 'Stop'
$Root = Split-Path (Split-Path $PSScriptRoot)
$script:Failures = 0

function Check([string]$Name, $Actual, $Expected) {
    if ("$Actual" -ceq "$Expected") { Write-Host "  ok    $Name" }
    else { Write-Host "  FAIL  $Name`n        expected '$Expected'`n        actual   '$Actual'"; $script:Failures++ }
}

# The PE header fields that tell a console program (subsystem 3) from a Windows one (subsystem 2).
function New-Exe([string]$Path, [int]$Subsystem) {
    New-Item -ItemType Directory -Force (Split-Path $Path) | Out-Null
    $bytes = [byte[]]::new(512)
    $bytes[0] = 0x4D; $bytes[1] = 0x5A    # MZ
    $bytes[0x3C] = 0x80                   # where the PE header starts
    $bytes[0x80] = 0x50; $bytes[0x81] = 0x45
    $bytes[0x80 + 0x5C] = $Subsystem
    [IO.File]::WriteAllBytes($Path, $bytes)
    $Path
}

$script:NextId = 2000000000
function New-Process([string]$Path, [string]$Arguments, [int]$MB, [int]$Parent = 0) {
    [pscustomobject]@{
        ProcessId = $script:NextId++; ParentProcessId = $Parent; SessionId = (Get-Process -Id $PID).SessionId
        Name = Split-Path $Path -Leaf; BaseName = [IO.Path]::GetFileNameWithoutExtension($Path)
        ExecutablePath = $Path; CommandLine = "`"$Path`" $Arguments"; PrivateMB = $MB
    }
}

$out = Join-Path ([IO.Path]::GetTempPath()) "memory-saver-test-$PID"
New-Item -ItemType Directory -Force $out | Out-Null
try {
    $text = Get-Content (Join-Path $Root 'memory-saver.ps1') -Raw
    $functions = Join-Path $out 'memory-saver.ps1'
    Set-Content $functions $text.Substring(0, $text.LastIndexOf('switch ($Mode)'))
    . $functions -Mode Status
    $env:LOCALAPPDATA = $out    # the install root the fixture apps sit under

    $app = New-Exe (Join-Path $out 'App\app.exe') 2
    $helper = New-Exe (Join-Path $out 'App\helper.exe') 3
    $tool = New-Exe (Join-Path $out 'Tools\tail.exe') 3
    $launcher = New-Process $app '--hidden' 150
    $processes = @(
        $launcher
        New-Process $helper 'serve' 50 $launcher.ProcessId
        New-Process $helper 'watch' 50               # its parent has exited, as a background job's has
        New-Process $tool '-f one.log' 150
        New-Process $tool '-f two.log' 150
        New-Process (Join-Path $env:ProgramFiles 'Git\usr\bin\mintty.exe') '' 150
    )

    $groups = @(Get-OtherAppGroups $processes)
    Check 'only the folder with a Windows program is offered: not command-line tools, not Git' ($groups.Name -join ', ') (Join-Path $out 'App')
    $offered = $groups | Where-Object Name -eq (Join-Path $out 'App')
    Check 'its command-line helpers count toward its memory and close with it' $offered.Group.Count 3

    $launches = @(Close-OtherApp $offered $processes)
    Check 'the app is started again with its arguments, its command-line helpers are not' `
        (($launches | ForEach-Object { "$(Split-Path $_.Path -Leaf) $($_.Arguments)" }) -join '; ') 'app.exe --hidden'

    Check 'a file that cannot be read is not a Windows program' (Test-WindowsProgram (Join-Path $out 'gone.exe')) 'False'
}
finally { Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue }

if ($script:Failures) { Write-Host "$script:Failures check(s) failed."; exit 1 }
