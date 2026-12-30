# Builds SysWidget and runs its checks: the translation files (tools\check-lang.ps1) and the self-test
# (SysWidget.exe --selftest), which goes through every mode, look and language off screen and writes
# obj\selftest.txt. Then the animation bench (SysWidget.exe --animbench): it plays the card, the liquid move, the drag ball and
# the handover on the real screen for about a minute (a second widget appears and moves; nothing is saved), checks frame rates,
# that nothing shows at the destination early or blinks after landing, that the overlay gets the size it asks for on every
# monitor, and that nothing is left running; it writes obj\animbench.txt. Pass -NoBench where there is no screen (a build server).
# Safe to run while SysWidget is running. Exit code 0 = everything passed.
param([switch]$NoBuild, [switch]$NoBench)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
Push-Location $root
try {
    if (-not $NoBuild) { cmd /c build.bat | Out-Host; if ($LASTEXITCODE) { throw 'build failed' } }
    & powershell -NoProfile -ExecutionPolicy Bypass -File (Join-Path $root 'tools\check-lang.ps1') | Out-Null
    $lang = $LASTEXITCODE
    $report = Join-Path $root 'obj\selftest.txt'
    New-Item (Join-Path $root 'obj') -ItemType Directory -Force | Out-Null
    $p = Start-Process (Join-Path $root 'SysWidget.exe') -ArgumentList '--selftest', "`"$report`"" -Wait -PassThru
    if (Test-Path $report) { Get-Content $report -Encoding UTF8 }
    $bench = 0
    if (-not $NoBench) {
        $br = Join-Path $root 'obj\animbench.txt'
        Remove-Item $br -ErrorAction SilentlyContinue
        $b = Start-Process (Join-Path $root 'SysWidget.exe') -ArgumentList '--animbench', "`"$br`"" -Wait -PassThru
        if (Test-Path $br) { Get-Content $br -Encoding UTF8 | Where-Object { $_ -match '^(FAIL|BENCH RESULT|SKIPPED|CRASH)' } } else { 'animation bench: no report written'; $bench = 2 }
        if ($b.ExitCode) { $bench = $b.ExitCode }
    }
    if ($lang -or $p.ExitCode -or $bench) { "FAILED (translations: exit $lang, self-test: $($p.ExitCode) failed checks, animation bench: exit $bench)"; exit 1 }
    'All checks passed.'
} finally { Pop-Location }
