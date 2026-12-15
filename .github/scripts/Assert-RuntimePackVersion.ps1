<#
.SYNOPSIS
  Fails when the self-contained publish would bundle a .NET runtime below the minimum patch.

.DESCRIPTION
  WindowsMCP.NET ships self-contained, so every release carries the runtime packs that the
  SDK on the build machine resolves. A runner image that still has an old SDK preinstalled
  is enough to ship a vulnerable runtime: releases 2026.12.1-2026.12.4 bundled 10.0.15
  although setup-dotnet asked for '10.0.x', because the image's 10.0.404 already satisfied it.

  The check asks MSBuild for the RuntimePack items of the project, i.e. the exact packs that
  publish will copy into the exe, instead of `dotnet --list-runtimes` (what is installed on the
  runner, which a self-contained publish does not use) or the SDK version (only an indirect
  proxy, and different per feature band: 10.0.116 and 10.0.405 both bring 10.0.16).

  Raise -MinimumVersion when a .NET security patch must reach the next release.
#>
param(
    [string] $Project = 'src/WindowsMCP.NET/WindowsMCP.NET.csproj',

    # 10.0.16: CVE-2026-128145 (GHSA-jhxf-6qff-p2jg) and CVE-2026-136570 (GHSA-mr7c-36pq-2g89),
    # DoS through crafted JSON on the network-facing JSON-RPC endpoint.
    [version] $MinimumVersion = '10.0.16',

    [string] $RuntimeIdentifier = 'win-x64'
)

$ErrorActionPreference = 'Stop'

$json = & dotnet msbuild $Project -nologo `
    -t:ProcessFrameworkReferences `
    -getItem:RuntimePack `
    -p:Configuration=Release `
    -p:RuntimeIdentifier=$RuntimeIdentifier
if ($LASTEXITCODE -ne 0) {
    Write-Output ($json -join "`n")
    throw "dotnet msbuild could not resolve the runtime packs of $Project (exit code $LASTEXITCODE)."
}

$packs = @(($json -join "`n" | ConvertFrom-Json).Items.RuntimePack)

# Without the NETCore pack the query no longer means what it did (project no longer
# self-contained, or the SDK renamed the item): fail loudly rather than pass silently.
if (-not ($packs | Where-Object FrameworkName -eq 'Microsoft.NETCore.App')) {
    throw "No Microsoft.NETCore.App runtime pack resolved for $Project; the runtime version cannot be verified."
}

$tooOld = @()
foreach ($pack in $packs) {
    # Strip a prerelease suffix ('10.0.0-rc.2...') so [version] can parse it; a prerelease
    # of the minimum counts as below it, which is the safe side.
    $raw = $pack.NuGetPackageVersion
    $parsed = [version]($raw -replace '-.*$', '')
    $ok = $parsed -ge $MinimumVersion -and $raw -notmatch '-'
    Write-Output ('{0,-30} {1,-12} {2}' -f $pack.FrameworkName, $raw, ($(if ($ok) { 'ok' } else { "BELOW $MinimumVersion" })))
    if (-not $ok) { $tooOld += "$($pack.FrameworkName) $raw" }
}

if ($tooOld.Count -gt 0) {
    $sdk = (& dotnet --version)
    $message = "SDK $sdk would bundle $($tooOld -join ', '); the minimum is $MinimumVersion. " +
               'Install a newer SDK (setup-dotnet resolves 10.0.x to the newest release once it is published), ' +
               'or remove a RuntimeFrameworkVersion / TargetLatestRuntimePatch=false that pins an older pack.'
    if ($env:GITHUB_ACTIONS -eq 'true') { Write-Output "::error title=Outdated .NET runtime::$message" }
    throw $message
}
