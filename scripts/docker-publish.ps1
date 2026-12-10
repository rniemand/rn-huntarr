<#
.SYNOPSIS
  Builds and tests the solution, then builds the rn-huntarr Docker image and pushes it to Docker Hub.
  Stops before the Docker build if any test fails.

.EXAMPLE
  ./scripts/docker-publish.ps1 -User myhubuser
  Builds myhubuser/rn-huntarr:<version> and :latest for linux/amd64, then pushes both.

.EXAMPLE
  ./scripts/docker-publish.ps1 -User myhubuser -Platform linux/amd64,linux/arm64
  Multi-arch build; buildx pushes straight to the registry (a multi-arch image cannot be loaded locally).

.EXAMPLE
  ./scripts/docker-publish.ps1 -User myhubuser -NoPush
  Build and tag only.

.EXAMPLE
  ./scripts/docker-publish.ps1 -User myhubuser -SkipTests
  Skip the dotnet build/test step and go straight to the Docker build.
#>
param(
    # Docker Hub user or organisation. Falls back to $env:DOCKERHUB_USER.
    [string]$User = $env:DOCKERHUB_USER,
    # Defaults to <Version> in Directory.Build.props.
    [string]$Version,
    [string[]]$Platform = @('linux/amd64'),
    [switch]$NoPush,
    # Tests run by default; this skips them.
    [switch]$SkipTests
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot

if (-not $User) { throw 'Pass -User <docker hub user> or set $env:DOCKERHUB_USER.' }
if (-not $Version) { $Version = ([xml](Get-Content (Join-Path $root 'Directory.Build.props'))).Project.PropertyGroup.Version }
if (-not $Version) { throw 'No -Version given and none found in Directory.Build.props.' }

if ($SkipTests) {
    Write-Host 'Skipping tests (-SkipTests).' -ForegroundColor Yellow
} else {
    $sln = Join-Path $root 'RnHuntarr.slnx'
    Write-Host 'Building and testing the solution' -ForegroundColor Cyan
    # dotnet test builds first, so a compile error also stops here.
    & dotnet test $sln -c Release --nologo
    if ($LASTEXITCODE -ne 0) { throw "Tests failed (dotnet test exit $LASTEXITCODE); see the output above. Nothing built or pushed." }
    Write-Host 'All tests passed.' -ForegroundColor Green
}

$image = "$User/rn-huntarr"
$tags = @("${image}:$Version", "${image}:latest")
$multiArch = $Platform.Count -gt 1

$buildArgs = @('buildx', 'build', '--platform', ($Platform -join ','), '--pull')
foreach ($t in $tags) { $buildArgs += @('-t', $t) }
# A multi-arch image can't be loaded into the local image store, so buildx pushes it as part of the build.
if ($multiArch) { $buildArgs += $(if ($NoPush) { @() } else { '--push' }) } else { $buildArgs += '--load' }
$buildArgs += $root

Write-Host "Building $($tags -join ', ') for $($Platform -join ', ')" -ForegroundColor Cyan
& docker @buildArgs
if ($LASTEXITCODE -ne 0) { throw "docker build failed (exit $LASTEXITCODE); nothing pushed." }

if ($NoPush) { Write-Host 'Build succeeded; -NoPush set, skipping push.' -ForegroundColor Green; return }

if (-not $multiArch) {
    foreach ($t in $tags) {
        Write-Host "Pushing $t" -ForegroundColor Cyan
        & docker push $t
        if ($LASTEXITCODE -ne 0) { throw "docker push $t failed (exit $LASTEXITCODE). Run 'docker login' first?" }
    }
}
Write-Host "Published $($tags -join ', ')" -ForegroundColor Green
