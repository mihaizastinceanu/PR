# Task 2: runs the program on the 8 files from the USB drive with 1, 2 and 4 threads.
# Before EVERY run it waits until you have ejected, unplugged and plugged the drive back in,
# so that nothing comes from the Windows file cache.
#
# Usage (from this folder, after copying the "parts" folder to the drive):
#   powershell -ExecutionPolicy Bypass -File .\run-task2.ps1 -Dir E:\parts

param(
    [Parameter(Mandatory = $true)][string]$Dir,
    [int[]]$Threads = @(1, 2, 4),
    [string]$Csv = "results.csv"
)

$ErrorActionPreference = "Stop"
$exe = Join-Path $PSScriptRoot "Lab1\bin\Release\net8.0\Lab1.exe"
if (-not (Test-Path $exe)) {
    dotnet build (Join-Path $PSScriptRoot "Lab1\Lab1.csproj") -c Release
}

foreach ($t in $Threads) {
    Write-Host ""
    Write-Host "=== Run with $t thread(s) ===" -ForegroundColor Cyan
    Write-Host "1) Eject the drive (Safely Remove Hardware)  2) unplug it  3) plug it back in."
    Read-Host "Press Enter when the drive is back"
    while (-not (Test-Path $Dir)) {
        Read-Host "$Dir is not visible yet. Press Enter to check again"
    }
    & $exe task2 --dir $Dir --threads $t --csv $Csv
}

Write-Host "Done. Results appended to $Csv"
