<#
Builds our preloader patchers, runs them on a copy of the game's Assembly-CSharp.dll and writes the result to
spt-realism-common-lib-prepatch\References\Assembly-CSharp.dll (plus a .manifest.txt listing what was added).
Plugins that read patcher-added fields compile against that file. Re-run whenever a patcher changes.
#>
param(
    # SPT install folder. Defaults to the SptDir the builds use (SptDir environment variable or SptPath.user.props).
    [string]$SptDir,
    [string]$Configuration = 'Release'
)

$ErrorActionPreference = 'Stop'

$repoDir = Split-Path $PSScriptRoot -Parent
$clientModsDir = Split-Path $repoDir -Parent
$toolProj = Join-Path $PSScriptRoot 'PatchedReferenceBuilder\PatchedReferenceBuilder.csproj'

$sptArg = @(); if ($SptDir) { $sptArg = @("-p:SptDir=$SptDir") }
$managedDir = (dotnet msbuild $toolProj -nologo -getProperty:ManagedDir @sptArg).Trim()
if (-not $managedDir) { throw 'SptDir is not set. Pass -SptDir, or set it as in README.md.' }

# Every preloader patcher project that changes Assembly-CSharp, relative to the folder holding the repos. Add new ones here.
$patcherProjects = @(
    'spt-realism-common-lib-prepatch\spt-realism-common-lib-prepatch.csproj'
)

$patcherDlls = foreach ($rel in $patcherProjects) {
    $proj = Join-Path $clientModsDir $rel
    Write-Host "Building $rel ($Configuration)"
    dotnet build $proj -c $Configuration -nologo -v q @sptArg | Out-Host
    if ($LASTEXITCODE -ne 0) { throw "Build failed: $rel" }
    (dotnet msbuild $proj -nologo "-p:Configuration=$Configuration" -getProperty:TargetPath).Trim()
}

$toolArgs = @(
    '--managed', $managedDir.TrimEnd('\'),
    '--out', (Join-Path $repoDir 'References\Assembly-CSharp.dll')
)
foreach ($dll in $patcherDlls) { $toolArgs += @('--patcher', $dll) }

dotnet run --project $toolProj -c Release @sptArg -- @toolArgs
if ($LASTEXITCODE -ne 0) { throw "PatchedReferenceBuilder failed (exit $LASTEXITCODE)." }
