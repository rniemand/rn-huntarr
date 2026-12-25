<#
.SYNOPSIS
  Builds and tests the solution and builds the rn-huntarr Docker image, then pushes it to Docker Hub.
  A single-platform image is built while the tests run, under a temporary tag; it gets its real tags, and is pushed,
  only if every test passes. A multi-platform build pushes as it builds, so it starts after the tests.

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

$image = "$User/rn-huntarr"
$tags = @("${image}:$Version", "${image}:latest")
$multiArch = $Platform.Count -gt 1
$candidate = "rn-huntarr:candidate-$Version"

function Get-BuildArgs([string[]]$tagList) {
    $a = @('buildx', 'build', '--platform', ($Platform -join ','), '--pull')
    foreach ($t in $tagList) { $a += @('-t', $t) }
    # A multi-arch image can't be loaded into the local image store, so buildx pushes it as part of the build.
    if ($multiArch) { $a += $(if ($NoPush) { @() } else { '--push' }) } else { $a += '--load' }
    $a + $root
}

# Single platform: build the image alongside the tests (a temporary tag until they pass).
$build = $null
if (-not $multiArch) {
    Write-Host "Building the image for $($Platform -join ', ') (alongside the tests)" -ForegroundColor Cyan
    $build = Start-Job -ScriptBlock { param($a) & docker @a 2>&1; "EXIT:$LASTEXITCODE" } -ArgumentList (, (Get-BuildArgs @($candidate)))
}

try {
    if ($SkipTests) {
        Write-Host 'Skipping tests (-SkipTests).' -ForegroundColor Yellow
    } else {
        $sln = Join-Path $root 'RnHuntarr.slnx'
        Write-Host 'Building and testing the solution' -ForegroundColor Cyan
        # Apart, so that a build that fails (a file that is in use, say) isn't taken for a failing test.
        & dotnet build $sln -c Release --nologo
        if ($LASTEXITCODE -ne 0) { throw "The build failed (exit $LASTEXITCODE), before any test ran; see the output above. Nothing tagged or pushed." }
        & dotnet test $sln -c Release --no-build --nologo
        if ($LASTEXITCODE -ne 0) { throw "Tests failed (dotnet test exit $LASTEXITCODE); see the output above. Nothing tagged or pushed." }
        Write-Host 'All tests passed.' -ForegroundColor Green
    }

    if ($build) {
        $out = Receive-Job $build -Wait -AutoRemoveJob
        $build = $null
        $exit = ($out | Select-Object -Last 1) -replace '^EXIT:', ''
        if ($exit -ne '0') { $out | Select-Object -SkipLast 1 | Out-Host; throw "docker build failed (exit $exit); nothing pushed." }
        foreach ($t in $tags) { & docker tag $candidate $t; if ($LASTEXITCODE -ne 0) { throw "docker tag $t failed." } }
        & docker rmi $candidate | Out-Null
        Write-Host "Built $($tags -join ', ')" -ForegroundColor Green
    } else {
        Write-Host "Building $($tags -join ', ') for $($Platform -join ', ')" -ForegroundColor Cyan
        $buildArgs = Get-BuildArgs $tags
        & docker @buildArgs
        if ($LASTEXITCODE -ne 0) { throw "docker build failed (exit $LASTEXITCODE); nothing pushed." }
    }
} finally {
    if ($build) { Stop-Job $build; Remove-Job $build -Force } # the tests failed: drop the half-built candidate
}

if ($NoPush) { Write-Host 'Build succeeded; -NoPush set, skipping push.' -ForegroundColor Green; return }

if (-not $multiArch) {
    foreach ($t in $tags) {
        Write-Host "Pushing $t" -ForegroundColor Cyan
        & docker push $t
        if ($LASTEXITCODE -ne 0) { throw "docker push $t failed (exit $LASTEXITCODE). Run 'docker login' first?" }
    }
}
Write-Host "Published $($tags -join ', ')" -ForegroundColor Green
