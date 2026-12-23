<#
.SYNOPSIS
  Runs every check a change must pass: the UI's type check, tests and build, and the .NET build and tests.
  The UI's type check and tests run alongside the rest. The UI is built before the .NET app, which picks up its files.

.EXAMPLE
  ./scripts/check.ps1
#>
$root = Split-Path -Parent $PSScriptRoot
$ui = Join-Path $root 'ui'
$clock = [System.Diagnostics.Stopwatch]::StartNew()
$failed = @()

$jobs = [ordered]@{
    'UI type check' = 'npx svelte-check --fail-on-warnings'
    'UI tests'      = 'npm test'
}
$running = foreach ($name in $jobs.Keys) {
    Start-Job -Name $name -ArgumentList $ui, $jobs[$name] -ScriptBlock {
        param($dir, $command)
        Set-Location $dir
        Invoke-Expression "$command 2>&1" | Out-String -Stream
        "EXIT:$LASTEXITCODE"
    }
}

try {
    $steps = [ordered]@{
        'UI build'   = { Push-Location $ui; try { npx vite build --logLevel error } finally { Pop-Location } }
        '.NET build' = { dotnet build (Join-Path $root 'RnHuntarr.slnx') --nologo -v quiet }
        '.NET tests' = { dotnet test (Join-Path $root 'RnHuntarr.slnx') --no-build --nologo }
    }
    foreach ($name in $steps.Keys) {
        Write-Host "$name" -ForegroundColor Cyan
        & $steps[$name] | Out-Host
        if ($LASTEXITCODE -ne 0) { $failed += $name; break } # the next step needs this one
    }
    foreach ($job in $running) {
        $out = @(Receive-Job $job -Wait)
        if ($out[-1] -ne 'EXIT:0') {
            $failed += $job.Name
            Write-Host "$($job.Name)" -ForegroundColor Cyan
            $out | Select-Object -SkipLast 1 | Out-Host
        }
    }
} finally {
    $running | Remove-Job -Force
}

$took = "$([math]::Round($clock.Elapsed.TotalSeconds)) s"
if ($failed) { Write-Host "Failed after ${took}: $($failed -join ', ')" -ForegroundColor Red; exit 1 }
Write-Host "Everything passed in $took." -ForegroundColor Green
