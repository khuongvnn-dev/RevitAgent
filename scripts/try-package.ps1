<#
.SYNOPSIS
    Starts a packaged RevitAgent once, with a data folder of its own, and fails when the dashboard does not come up.
.DESCRIPTION
    Installed copies update themselves, so a release that does not start would break all of them.
.PARAMETER Package
    RevitAgentApp-win-Portable.zip made by package-release.ps1.
#>
param(
    [Parameter(Mandatory)]
    [string]$Package
)

$ErrorActionPreference = "Stop"

$dir = Join-Path ([IO.Path]::GetTempPath()) "revitagent-try-$PID"
Expand-Archive -LiteralPath $Package -DestinationPath $dir
$env:REVITAGENT_HOME = Join-Path $dir "data"

function Read-Log {
    Get-ChildItem (Join-Path $env:REVITAGENT_HOME "logs") -Filter "gateway-*.log" -ErrorAction SilentlyContinue | Get-Content -Raw
}

$app = Start-Process (Join-Path $dir "current\RevitAgent.Host.exe") -WindowStyle Hidden -PassThru
try {
    $until = (Get-Date).AddSeconds(90)
    do {
        Start-Sleep -Seconds 1
        $log = Read-Log
        $started = $log -match "Dashboard Started"
        $failed = $app.HasExited -or $log -match "could not start|Unhandled exception"
    } until ($started -or $failed -or (Get-Date) -gt $until)

    if ($started) {
        Start-Sleep -Seconds 5 # it must also stay alive
        $log = Read-Log
        $failed = $app.HasExited -or $log -match "Unhandled exception"
    }

    Write-Host $log
    if (-not $started -or $failed) { throw "The packaged dashboard does not start." }

    # The other program in the package, which AI clients start.
    & (Join-Path $dir "current\RevitAgent.Shim.exe") report
    if ($LASTEXITCODE -ne 0) { throw "The packaged Shim does not work." }
    Write-Host "The package works."
}
finally {
    Stop-Process -Id $app.Id -Force -ErrorAction SilentlyContinue
    $app.WaitForExit()
    Remove-Item $dir -Recurse -Force
}
