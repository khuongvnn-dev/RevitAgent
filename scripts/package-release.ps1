<#
.SYNOPSIS
    Builds the RevitAgent release: Host + Shim (one build) and the Bridge for every Revit year, packed with Velopack.
.DESCRIPTION
    Output (in -OutDir):
      RevitAgentApp-win-Setup.exe      installer for end users (double-click, installs per user, no admin)
      RevitAgentApp-<ver>-full.nupkg   full package used by the in-app updater
      releases.win.json                update feed read from the GitHub Release
    Layout inside the app folder:
      RevitAgent.Host.exe, RevitAgent.Shim.exe, ...
      bridge\R22 ... bridge\R26\RevitAgent.Bridge.dll   (the Host installs these into Revit)
      LICENSE.txt, THIRD-PARTY-NOTICES.txt
    Requires the .NET 10 SDK, the .NET 8 SDK and .NET Framework 4.8 targeting pack (for the Revit 2022-2024 Bridge),
    and vpk in the version of the Velopack package in RevitAgent.Host.csproj:  dotnet tool install -g vpk --version 1.2.161
.PARAMETER Version
    Semantic version of the release, for example 2.1.0 (Stable) or 2.1.0-pre.3 (Pre).
.PARAMETER OutDir
    Where the packaged files go. Default: <repo>\releases.
.EXAMPLE
    powershell -ExecutionPolicy Bypass -File scripts\package-release.ps1 -Version 2.1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$Version,

    [string]$OutDir
)

$ErrorActionPreference = "Stop"
$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
if (-not $OutDir) { $OutDir = Join-Path $repoRoot "releases" }
$publishDir = Join-Path $repoRoot "artifacts\app"

if (Test-Path $publishDir) { Remove-Item $publishDir -Recurse -Force }
New-Item -ItemType Directory -Force -Path $publishDir | Out-Null
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null

# 1. Host and Shim: one .NET 10 build each, self-contained so end users do not need a .NET install.
foreach ($project in @("src\RevitAgent.Host\RevitAgent.Host.csproj", "src\RevitAgent.Shim\RevitAgent.Shim.csproj")) {
    dotnet publish (Join-Path $repoRoot $project) -c Release -r win-x64 --self-contained true `
        -p:Version=$Version -p:InformationalVersion=$Version -o $publishDir
    if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed for $project" }
}

# 2. Bridge: one build per Revit year (net48 for 2022-2024, net8 for 2025-2026), copied to bridge\R<yy>.
& (Join-Path $PSScriptRoot "build-bridge.ps1") -Configuration Release -Version $Version
if ($LASTEXITCODE -ne 0) { throw "build-bridge.ps1 failed" }
$bridgeBin = Join-Path $repoRoot "src\RevitAgent.Bridge\bin\Release"
foreach ($yy in @("22", "23", "24", "25", "26")) {
    $src = Join-Path $bridgeBin "R$yy"
    if (-not (Test-Path (Join-Path $src "RevitAgent.Bridge.dll"))) { throw "Missing Bridge build for R$yy in $src" }
    $dst = Join-Path $publishDir "bridge\R$yy"
    New-Item -ItemType Directory -Force -Path $dst | Out-Null
    Copy-Item (Join-Path $src "RevitAgent.Bridge.dll") $dst
}

# 3. The licenses go with every copy.
foreach ($file in @("LICENSE", "THIRD-PARTY-NOTICES.md")) {
    Copy-Item (Join-Path $repoRoot $file) (Join-Path $publishDir ([IO.Path]::GetFileNameWithoutExtension($file) + ".txt"))
}

# 4. Pack with Velopack: setup exe + full package + update feed.
#    The pack id is also the install folder, %LocalAppData%\<pack id>. Setup replaces that folder and uninstall empties it, so
#    it must not be "RevitAgent": the gateway keeps its runs, audit and settings in %LocalAppData%\RevitAgent.
#    Keep it once a version is released: installed copies are identified by it.
#    No delta packages: AppUpdateService.cs says why.
vpk pack `
    --packId RevitAgentApp `
    --packTitle "RevitAgent" `
    --packAuthors "RevitAgent contributors" `
    --packVersion $Version `
    --packDir $publishDir `
    --runtime win-x64 `
    --mainExe RevitAgent.Host.exe `
    --outputDir $OutDir `
    --delta None
if ($LASTEXITCODE -ne 0) { throw "vpk pack failed" }

Write-Host "Release $Version packaged in $OutDir"
